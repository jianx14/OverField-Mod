using System;
namespace Chat.Protocol
{
    /// <summary>Arcade arena geometry and shared timeline. Coordinates are relative to the arena origin.</summary>
    public static class ArcadeRules
    {
        public const int BoardWidth = ArcadeProtocol.BoardWidth;
        public const int BlockCount = ArcadeProtocol.BlockCount;
        public const float BlockSize = 3f;
        public const float HeightAboveGround = 40f;
        public const int RoundDurationMs = (BlockCount - 1) * ArcadeProtocol.StepMs + ArcadeProtocol.WarningMs + 5000;
        public static int BlockAtStep(int seed, int step) { return ArcadeProtocol.BlockAtStep(seed, step); }
        public static float GetBlockX(int blockIndex) { Validate(blockIndex); return (blockIndex % BoardWidth - BoardWidth / 2) * BlockSize; }
        public static float GetBlockZ(int blockIndex) { Validate(blockIndex); return (blockIndex / BoardWidth - BoardWidth / 2) * BlockSize; }
        /// <summary>0 normal, 1 warning (red), 2 disappeared (renderer and collision disabled). elapsedMs is serverNow-startAt.</summary>
        public static int GetBlockState(int seed, int blockIndex, long elapsedMs)
        {
            Validate(blockIndex);
            for (int step = 0; step < BlockCount; step++)
                if (BlockAtStep(seed, step) == blockIndex)
                {
                    long warning = step * ArcadeProtocol.StepMs;
                    return elapsedMs < warning ? 0 : elapsedMs < warning + ArcadeProtocol.WarningMs ? 1 : 2;
                }
            return 0;
        }
        private static void Validate(int index) { if (index < 0 || index >= BlockCount) throw new ArgumentOutOfRangeException(nameof(index)); }
    }
}
