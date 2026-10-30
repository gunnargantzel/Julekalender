using System;

namespace Julekalender.DrawCore
{
    public enum DrawOutcome
    {
        Lose = 0,
        Win = 1,
        NoEligibleDoors = 2,
        CalendarClosed = 3,
        IdempotentReplay = 4
    }

    public sealed class DrawPlanResult
    {
        public DrawOutcome Outcome { get; set; }
        public Guid DoorId { get; set; }
        public string DoorLabel { get; set; }
        public int DrawNumber { get; set; }
        public int AttemptsRemainingForDoor { get; set; }
        public string PrizeName { get; set; }
        public string PrizeImageUrl { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// Pure planner: given a selected door and current counters, compute the next draw outcome.
    /// Does not mutate state — callers apply the result inside a concurrency-safe transaction.
    /// </summary>
    public static class DrawPlanner
    {
        private static readonly string[] LoseMessages =
        {
            "Rudolf stakk av med premien!",
            "Nissen trenger mer kaffe!",
            "Julemagien var litt treg i dag!",
            "Du fikk i det minste litt julestemning!",
            "En pepperkake hadde gjort susen!"
        };

        public static DrawPlanResult Plan(
            DoorSelection.Candidate door,
            Func<int, int> nextIntExclusive)
        {
            if (door == null)
            {
                return new DrawPlanResult
                {
                    Outcome = DrawOutcome.NoEligibleDoors,
                    Message = "Ingen premier er tilgjengelige akkurat nå."
                };
            }

            var nextDrawNumber = door.DrawCount + 1;
            var isWin = nextDrawNumber == door.WinnerPosition;
            var attemptsAfter = door.DeviceAttempts + 1;
            var remaining = Math.Max(0, door.MaxAttemptsPerDevice - attemptsAfter);

            if (isWin)
            {
                return new DrawPlanResult
                {
                    Outcome = DrawOutcome.Win,
                    DoorId = door.DoorId,
                    DoorLabel = door.Label,
                    DrawNumber = nextDrawNumber,
                    AttemptsRemainingForDoor = remaining,
                    PrizeName = door.PrizeName,
                    PrizeImageUrl = door.PrizeImageUrl,
                    Message = "HO HO HO! Du vant!"
                };
            }

            var messageIndex = nextIntExclusive(LoseMessages.Length);
            return new DrawPlanResult
            {
                Outcome = DrawOutcome.Lose,
                DoorId = door.DoorId,
                DoorLabel = door.Label,
                DrawNumber = nextDrawNumber,
                AttemptsRemainingForDoor = remaining,
                Message = LoseMessages[messageIndex]
            };
        }

        public static string PickLoseMessage(Func<int, int> nextIntExclusive)
        {
            return LoseMessages[nextIntExclusive(LoseMessages.Length)];
        }
    }
}
