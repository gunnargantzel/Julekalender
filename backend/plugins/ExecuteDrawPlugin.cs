using System;
using System.Linq;
using System.Security.Cryptography;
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

            const int maxRetries = 5;
            for (var attempt = 0; attempt < maxRetries; attempt++)
            {
                try
                {
                    var result = ExecuteOnce(service, requestId, tokenHash);
                    context.OutputParameters["jul_result"] = result.Result;
                    context.OutputParameters["jul_message"] = result.Message;
                    context.OutputParameters["jul_door"] = result.Door ?? string.Empty;
                    context.OutputParameters["jul_attemptsremaining"] = result.AttemptsRemaining ?? 0;
                    context.OutputParameters["jul_prizename"] = result.PrizeName ?? string.Empty;
                    context.OutputParameters["jul_claimcode"] = result.ClaimCode ?? string.Empty;
                    return;
                }
                catch (ConcurrencyException) when (attempt < maxRetries - 1)
                {
                    tracing.Trace("RowVersion conflict, retry {0}", attempt + 1);
                }
            }

            throw new InvalidPluginExecutionException("Draw aborted after concurrency retries.");
        }

        private static DrawOutput ExecuteOnce(IOrganizationService service, Guid requestId, string tokenHash)
        {
            // Idempotency via alternate key on jul_requestid
            var existing = QueryByRequestId(service, requestId);
            if (existing != null)
            {
                return FromExisting(existing);
            }

            var device = EnsureDevice(service, tokenHash);
            var now = DateTime.UtcNow;

            // Calendar closed check
            var calendar = QueryCalendar(service);
            if (calendar != null)
            {
                var lastDraw = calendar.GetAttributeValue<DateTime>("jul_lastdrawdate");
                // Compare in UTC; host should store/compare Oslo end-of-day externally when seeding.
                if (now > lastDraw.AddDays(1))
                {
                    return new DrawOutput { Result = "CLOSED", Message = "Trekningen er stengt etter 22. desember." };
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

            string claimCode = null;
            if (plan.Outcome == DrawOutcome.Win)
            {
                claimCode = CreateClaimCode();
                update["jul_status"] = new OptionSetValue(2); // won
                update["jul_winnerdeviceid"] = new EntityReference("jul_enhet", device.Id);
                update["jul_wonat"] = now;
            }

            try
            {
                // Optimistic concurrency — IfRowVersionMatches
                service.Update(update);
            }
            catch (Exception)
            {
                throw new ConcurrencyException();
            }

            var draw = new Entity("jul_trekning");
            draw["jul_lukeid"] = doorRef;
            draw["jul_enhetid"] = new EntityReference("jul_enhet", device.Id);
            draw["jul_drawnumber"] = plan.DrawNumber;
            draw["jul_result"] = new OptionSetValue(plan.Outcome == DrawOutcome.Win ? 1 : 0);
            draw["jul_requestid"] = requestId.ToString();
            draw["jul_createdat"] = now;
            draw["jul_message"] = plan.Message;

            try
            {
                service.Create(draw);
            }
            catch (Exception)
            {
                throw new ConcurrencyException();
            }

            if (plan.Outcome == DrawOutcome.Win)
            {
                var win = new Entity("jul_gevinst");
                win["jul_lukeid"] = doorRef;
                win["jul_enhetid"] = new EntityReference("jul_enhet", device.Id);
                win["jul_wonat"] = now;
                win["jul_claimcodehash"] = Hash(claimCode);
                win["jul_status"] = new OptionSetValue(0); // unclaimed
                try
                {
                    service.Create(win);
                }
                catch (Exception)
                {
                    // Unique key on luke — abort to avoid double winner.
                    throw new InvalidPluginExecutionException("Prize already awarded for this door.");
                }
            }

            return new DrawOutput
            {
                Result = plan.Outcome == DrawOutcome.Win ? "WIN" : "LOSE",
                Message = plan.Message,
                Door = plan.DoorLabel,
                AttemptsRemaining = plan.AttemptsRemainingForDoor,
                PrizeName = plan.PrizeName,
                ClaimCode = claimCode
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

                var day = e.GetAttributeValue<DateTime>("jul_date").Day;
                var slot = e.GetAttributeValue<string>("jul_slot") ?? "A";
                list.Add(new DoorSelection.Candidate
                {
                    DoorId = e.Id,
                    Label = day + slot,
                    DrawCount = e.GetAttributeValue<int>("jul_drawcount"),
                    MaxDraws = 30,
                    DeviceAttempts = attempts,
                    MaxAttemptsPerDevice = 2,
                    IsWon = false,
                    Status = "available",
                    AvailableFrom = e.GetAttributeValue<DateTime>("jul_availablefrom"),
                    WinnerPosition = e.GetAttributeValue<int>("jul_winnerposition"),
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

        private static DrawOutput FromExisting(Entity draw)
        {
            var resultOpt = draw.GetAttributeValue<OptionSetValue>("jul_result");
            var isWin = resultOpt != null && resultOpt.Value == 1;
            return new DrawOutput
            {
                Result = isWin ? "WIN" : "LOSE",
                Message = draw.GetAttributeValue<string>("jul_message") ?? "",
                Door = "",
                AttemptsRemaining = 0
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

        private static string CreateClaimCode()
        {
            const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
            var chars = new char[10];
            for (var i = 0; i < chars.Length; i++)
            {
                chars[i] = alphabet[SecureRandom.Next(alphabet.Length)];
            }

            return "JUL-" + new string(chars);
        }

        private static string Hash(string value)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(value.Trim().ToUpperInvariant()));
                return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
            }
        }

        private sealed class DrawOutput
        {
            public string Result { get; set; }
            public string Message { get; set; }
            public string Door { get; set; }
            public int? AttemptsRemaining { get; set; }
            public string PrizeName { get; set; }
            public string ClaimCode { get; set; }
        }

        private sealed class ConcurrencyException : Exception
        {
        }
    }
}
