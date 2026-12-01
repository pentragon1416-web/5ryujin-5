using System;

namespace Goryujin.AI
{
    /// <summary>
    /// 実行環境が変わっても、同じシードから同じ値を返す乱数生成器です。
    /// </summary>
    public sealed class DeterministicRandom
    {
        public const string Version = "xorshift64star-v1";

        private ulong state;

        public DeterministicRandom(int seed)
        {
            state = unchecked((uint)seed) + 0x9E3779B97F4A7C15UL;
            if (state == 0)
            {
                state = 0xD1B54A32D192ED03UL;
            }
        }

        public int Next(int maxExclusive)
        {
            if (maxExclusive <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxExclusive));
            }

            return (int)(NextUInt64() % (uint)maxExclusive);
        }

        /// <summary>
        /// 連続したシードでも抽選結果が偏りにくいよう、乱数の上位ビットを使います。
        /// 自己対戦で訪問回数から手を抽選するときに使用します。
        /// </summary>
        public int NextForSampling(int maxExclusive)
        {
            if (maxExclusive <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxExclusive));
            }

            return (int)((NextUInt64() >> 32) % (uint)maxExclusive);
        }

        private ulong NextUInt64()
        {
            ulong value = state;
            value ^= value >> 12;
            value ^= value << 25;
            value ^= value >> 27;
            state = value;
            return value * 2685821657736338717UL;
        }
    }
}
