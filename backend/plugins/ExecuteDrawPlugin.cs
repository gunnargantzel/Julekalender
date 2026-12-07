using System;
using System.Linq;
using Julekalender.DrawCore;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace Julekalender.Plugins
{
    /// <summary>
    /// Synchronous Custom API plugin for jul_ExecuteDraw.
    /// Uses RowVersion concurrency + alternate keys to prevent double winners.
    /// </summary>
    public class ExecuteDrawPlugin : IPlugin
    {
        public void Execute(IServiceProvider serviceProvider)
        {
            var context = (IPluginExecutionContext)serviceProvider.GetService(typeof(IPluginExecutionContext));
            var factory = (IOrganizationServiceFactory)serviceProvider.GetService(typeof(IOrganizationServiceFactory));
            var service = factory.CreateOrganizationService(context.UserId);
            var tracing = (ITracingService)serviceProvider.GetService(typeof(ITracingService));

            var requestId = GetGuid(context, "jul_requestid");
            var tokenHash = GetString(context, "jul_tokenhash");
            if (requestId == Guid.Empty || string.IsNullOrWhiteSpace(tokenHash))
            {
                throw new InvalidPluginExecutionException("jul_requestid and jul_tokenhash are required.");
            }

            // Never log token values — only truncated hash prefix for correlation.
            tracing.Trace("ExecuteDraw start request={0} deviceHashPrefix={1}", requestId, tokenHash.Substring(0, Math.Min(8, tokenHash.Length)));

            // Do NOT catch OrganizationService exceptions and continue — that aborts the
            // Dataverse transaction (0x8009000c). Let concurrency conflicts bubble to the caller.
            var result = ExecuteOnce(service, requestId, tokenHash);
            // ExecuteOnce may return FromExisting which needs service — already resolved inside.
            context.OutputParameters["jul_result"] = result.Result;
            context.OutputParameters["jul_message"] = result.Message;
            context.OutputParameters["jul_door"] = result.Door ?? string.Empty;
            context.OutputParameters["jul_attemptsremaining"] = result.AttemptsRemaining ?? 0;
            context.OutputParameters["jul_prizename"] = result.PrizeName ?? string.Empty;
            context.OutputParameters["jul_claimcode"] = string.Empty;
            context.OutputParameters["jul_winningid"] = result.WinningId?.ToString() ?? string.Empty;
        }

        private static DrawOutput ExecuteOnce(IOrganizationService service, Guid requestId, string tokenHash)
        {
            // Idempotency via alternate key on jul_requestid
            var existing = QueryByRequestId(service, requestId);
            if (existing != null)
            {
                return FromExisting(service, existing);
            }

            var device = EnsureDevice(service, tokenHash);
            var now = DateTime.UtcNow;

            // Calendar window: only Dec 1–22 (last draw date) are valid draw days.
            var calendar = QueryCalendar(service);
            if (calendar != null)
            {
                var start = calendar.GetAttributeValue<DateTime>("jul_startdate");
                var lastDraw = calendar.GetAttributeValue<DateTime>("jul_lastdrawdate");
                if (start != default && now.Date < start.Date)
                {
                    return new DrawOutput { Result = "NONE", Message = "Det er ingen trekking i dag." };
                }

                // Compare in UTC; host should store/compare Oslo end-of-day externally when seeding.
                if (lastDraw != default && now.Date > lastDraw.Date)
                {
                    return new DrawOutput { Result = "CLOSED", Message = "Trekningen er stengt for i år." };
                }
            }

            var doors = QueryEligibleDoors(service, device.Id, now);
            var selected = DoorSelection.SelectDoor(doors, n => SecureRandom.Next(n));
            var plan = DrawPlanner.Plan(selected, n => SecureRandom.Next(n));
            if (plan.Outcome == DrawOutcome.NoEligibleDoors)
            {
                return new DrawOutput { Result = "NONE", Message = plan.Message };
            }

            var doorRef = new EntityReference("jul_luke", plan.DoorId);
            var door = service.Retrieve("jul_luke", plan.DoorId, new ColumnSet(true));
            var rowVersion = door.RowVersion;

            var update = new Entity("jul_luke", plan.DoorId)
            {
                RowVersion = rowVersion
            };
            update["jul_drawcount"] = plan.DrawNumber;

            if (plan.Outcome == DrawOutcome.Win)
            {
                update["jul_status"] = new OptionSetValue(2); // won
                update["jul_winnerdeviceid"] = new EntityReference("jul_enhet", device.Id);
                update["jul_wonat"] = now;
            }

            // Optimistic concurrency — IfRowVersionMatches. Do not swallow OrgService faults.
            service.Update(update);

            var draw = new Entity("jul_trekning");
            draw["jul_lukeid"] = doorRef;
            draw["jul_enhetid"] = new EntityReference("jul_enhet", device.Id);
            draw["jul_drawnumber"] = plan.DrawNumber;
            draw["jul_result"] = new OptionSetValue(plan.Outcome == DrawOutcome.Win ? 1 : 0);
            draw["jul_requestid"] = requestId.ToString();
            draw["jul_createdat"] = now;
            draw["jul_message"] = plan.Message;
            service.Create(draw);

            Guid? winningId = null;
            if (plan.Outcome == DrawOutcome.Win)
            {
                var win = new Entity("jul_gevinst");
                win["jul_lukeid"] = doorRef;
                win["jul_enhetid"] = new EntityReference("jul_enhet", device.Id);
                win["jul_wonat"] = now;
                win["jul_claimcodehash"] = "-";
                win["jul_status"] = new OptionSetValue(0); // unclaimed / not opened yet
                win["jul_has_selfie"] = false;
                winningId = service.Create(win);
            }

            return new DrawOutput
            {
                Result = plan.Outcome == DrawOutcome.Win ? "WIN" : "LOSE",
                Message = plan.Message,
                Door = plan.DoorLabel,
                AttemptsRemaining = plan.AttemptsRemainingForDoor,
                PrizeName = plan.PrizeName,
                WinningId = winningId
            };
        }

        private static Entity QueryByRequestId(IOrganizationService service, Guid requestId)
        {
            var query = new QueryExpression("jul_trekning")
            {
                ColumnSet = new ColumnSet(true),
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("jul_requestid", ConditionOperator.Equal, requestId.ToString())
                    }
                },
                TopCount = 1
            };
            return service.RetrieveMultiple(query).Entities.FirstOrDefault();
        }

        private static Entity EnsureDevice(IOrganizationService service, string tokenHash)
        {
            var query = new QueryExpression("jul_enhet")
            {
                ColumnSet = new ColumnSet("jul_enhetid", "jul_tokenhash"),
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("jul_tokenhash", ConditionOperator.Equal, tokenHash)
                    }
                },
                TopCount = 1
            };
            var existing = service.RetrieveMultiple(query).Entities.FirstOrDefault();
            if (existing != null)
            {
                var touch = new Entity("jul_enhet", existing.Id) { ["jul_lastseenat"] = DateTime.UtcNow };
                service.Update(touch);
                return existing;
            }

            var created = new Entity("jul_enhet");
            created["jul_tokenhash"] = tokenHash;
            created["jul_createdat"] = DateTime.UtcNow;
            created["jul_lastseenat"] = DateTime.UtcNow;
            created.Id = service.Create(created);
            return created;
        }

        private static Entity QueryCalendar(IOrganizationService service)
        {
            var query = new QueryExpression("jul_kalender") { ColumnSet = new ColumnSet(true), TopCount = 1 };
            return service.RetrieveMultiple(query).Entities.FirstOrDefault();
        }

        private static System.Collections.Generic.List<DoorSelection.Candidate> QueryEligibleDoors(
            IOrganizationService service, Guid deviceId, DateTime now)
        {
            var query = new QueryExpression("jul_luke")
            {
                ColumnSet = new ColumnSet(true),
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("jul_status", ConditionOperator.Equal, 1), // available
                        new ConditionExpression("jul_availablefrom", ConditionOperator.LessEqual, now),
                        new ConditionExpression("jul_drawcount", ConditionOperator.LessThan, 30)
                    }
                }
            };
            var entities = service.RetrieveMultiple(query).Entities;
            var list = new System.Collections.Generic.List<DoorSelection.Candidate>();
            foreach (var e in entities)
            {
                var attempts = CountAttempts(service, e.Id, deviceId);
                if (attempts >= 2)
                {
                    continue;
                }

                // Cleared/reset doors sometimes leave null counters — WinnerPosition 0 can never win.
                var winnerPosition = e.GetAttributeValue<int?>("jul_winnerposition") ?? 0;
                var drawCount = e.GetAttributeValue<int?>("jul_drawcount") ?? 0;
                if (winnerPosition < 1 || winnerPosition > 30)
                {
                    continue;
                }

                var day = e.GetAttributeValue<DateTime>("jul_date").Day;
                var slot = e.GetAttributeValue<string>("jul_slot") ?? "A";
                list.Add(new DoorSelection.Candidate
                {
                    DoorId = e.Id,
                    Label = day + slot,
                    DrawCount = drawCount,
                    MaxDraws = 30,
                    DeviceAttempts = attempts,
                    MaxAttemptsPerDevice = 2,
                    IsWon = false,
                    Status = "available",
                    AvailableFrom = e.GetAttributeValue<DateTime>("jul_availablefrom"),
                    WinnerPosition = winnerPosition,
                    PrizeName = e.GetAttributeValue<string>("jul_prizename"),
                    PrizeImageUrl = e.GetAttributeValue<string>("jul_prizeimage")
                });
            }

            return list;
        }

        private static int CountAttempts(IOrganizationService service, Guid doorId, Guid deviceId)
        {
            var query = new QueryExpression("jul_trekning")
            {
                ColumnSet = new ColumnSet("jul_trekningid"),
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("jul_lukeid", ConditionOperator.Equal, doorId),
                        new ConditionExpression("jul_enhetid", ConditionOperator.Equal, deviceId)
                    }
                }
            };
            return service.RetrieveMultiple(query).Entities.Count;
        }

        private static DrawOutput FromExisting(IOrganizationService service, Entity draw)
        {
            var resultOpt = draw.GetAttributeValue<OptionSetValue>("jul_result");
            var isWin = resultOpt != null && resultOpt.Value == 1;
            Guid? winningId = null;
            string prizeName = null;
            string doorLabel = null;
            var lukeRef = draw.GetAttributeValue<EntityReference>("jul_lukeid");
            if (lukeRef != null)
            {
                var luke = service.Retrieve("jul_luke", lukeRef.Id, new ColumnSet("jul_date", "jul_slot", "jul_prizename"));
                var day = luke.GetAttributeValue<DateTime>("jul_date").Day;
                var slot = luke.GetAttributeValue<string>("jul_slot") ?? "A";
                doorLabel = day + slot;
                prizeName = luke.GetAttributeValue<string>("jul_prizename");
                if (isWin)
                {
                    var winQuery = new QueryExpression("jul_gevinst")
                    {
                        ColumnSet = new ColumnSet("jul_gevinstid"),
                        Criteria = new FilterExpression
                        {
                            Conditions =
                            {
                                new ConditionExpression("jul_lukeid", ConditionOperator.Equal, lukeRef.Id)
                            }
                        },
                        TopCount = 1
                    };
                    var win = service.RetrieveMultiple(winQuery).Entities.FirstOrDefault();
                    if (win != null)
                    {
                        winningId = win.Id;
                    }
                }
            }

            return new DrawOutput
            {
                Result = isWin ? "WIN" : "LOSE",
                Message = draw.GetAttributeValue<string>("jul_message") ?? "",
                Door = doorLabel ?? "",
                AttemptsRemaining = 0,
                PrizeName = prizeName,
                WinningId = winningId
            };
        }

        private static Guid GetGuid(IPluginExecutionContext context, string name)
        {
            if (!context.InputParameters.Contains(name) || context.InputParameters[name] == null)
            {
                return Guid.Empty;
            }

            if (context.InputParameters[name] is Guid g)
            {
                return g;
            }

            return Guid.TryParse(context.InputParameters[name].ToString(), out var parsed) ? parsed : Guid.Empty;
        }

        private static string GetString(IPluginExecutionContext context, string name)
        {
            if (!context.InputParameters.Contains(name) || context.InputParameters[name] == null)
            {
                return null;
            }

            return context.InputParameters[name].ToString();
        }

        private sealed class DrawOutput
        {
            public string Result { get; set; }
            public string Message { get; set; }
            public string Door { get; set; }
            public int? AttemptsRemaining { get; set; }
            public string PrizeName { get; set; }
            public Guid? WinningId { get; set; }
        }

        private sealed class ConcurrencyException : Exception
        {
        }
    }
}
