using System;
using System.Collections.Generic;
using System.Linq;

namespace Julekalender.DrawCore
{
    /// <summary>
    /// Shared draw selection logic used by mock store, domain services and Dataverse plugin.
    /// </summary>
    public static class DoorSelection
    {
        public sealed class Candidate
        {
            public Guid DoorId { get; set; }
            public string Label { get; set; }
            public int DrawCount { get; set; }
            public int MaxDraws { get; set; }
            public int DeviceAttempts { get; set; }
            public int MaxAttemptsPerDevice { get; set; }
            public bool IsWon { get; set; }
            public string Status { get; set; }
            public DateTimeOffset AvailableFrom { get; set; }
            public int WinnerPosition { get; set; }
            public string PrizeName { get; set; }
            public string PrizeImageUrl { get; set; }
        }

        public static IReadOnlyList<Candidate> FilterEligible(
            IEnumerable<Candidate> doors,
            DateTimeOffset now)
        {
            return doors
                .Where(d =>
                    !d.IsWon
                    && string.Equals(d.Status, "available", StringComparison.OrdinalIgnoreCase)
                    && d.AvailableFrom <= now
                    && d.DrawCount < d.MaxDraws
                    && d.DeviceAttempts < d.MaxAttemptsPerDevice)
                .ToList();
        }

        /// <summary>
        /// Prefer doors with the lowest used-draw ratio; break ties randomly.
        /// </summary>
        public static Candidate SelectDoor(IReadOnlyList<Candidate> eligible, Func<int, int> nextIntExclusive)
        {
            if (eligible == null || eligible.Count == 0)
            {
                return null;
            }

            var ordered = eligible
                .Select(d => new
                {
                    Door = d,
                    Ratio = d.MaxDraws <= 0 ? 1.0 : (double)d.DrawCount / d.MaxDraws
                })
                .GroupBy(x => x.Ratio)
                .OrderBy(g => g.Key)
                .First()
                .Select(x => x.Door)
                .ToList();

            if (ordered.Count == 1)
            {
                return ordered[0];
            }

            var index = nextIntExclusive(ordered.Count);
            return ordered[index];
        }
    }
}
