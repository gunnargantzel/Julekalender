using System;
using System.Security.Cryptography;

namespace Julekalender.DrawCore
{
    public static class SecureRandom
    {
        /// <summary>
        /// Cryptographically secure integer in [0, maxExclusive).
        /// Compatible with netstandard2.0 / net462 (no GetInt32 dependency).
        /// </summary>
        public static int Next(int maxExclusive)
        {
            if (maxExclusive <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxExclusive));
            }

            if (maxExclusive == 1)
            {
                return 0;
            }

            // Rejection sampling to avoid modulo bias.
            uint limit = (uint)maxExclusive;
            uint mask = uint.MaxValue;
            mask >>= 32 - (int)Math.Ceiling(Math.Log(maxExclusive, 2));

            var bytes = new byte[4];
            while (true)
            {
                using (var rng = RandomNumberGenerator.Create())
                {
                    rng.GetBytes(bytes);
                }

                var value = BitConverter.ToUInt32(bytes, 0) & mask;
                if (value < limit)
                {
                    return (int)value;
                }
            }
        }

        /// <summary>Inclusive min, exclusive max — mirrors RandomNumberGenerator.GetInt32(min, max).</summary>
        public static int Next(int minInclusive, int maxExclusive)
        {
            if (minInclusive >= maxExclusive)
            {
                throw new ArgumentOutOfRangeException(nameof(maxExclusive));
            }

            return minInclusive + Next(maxExclusive - minInclusive);
        }
    }
}
