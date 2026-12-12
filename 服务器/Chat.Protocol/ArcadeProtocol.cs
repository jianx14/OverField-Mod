using System;

#if ARCADE_MODULE
namespace ArcadeModule.Protocol
#else
namespace Chat.Protocol
#endif
{
    /// <summary>Portable Arcade constants and deterministic disappearing-floor schedule.</summary>
    public static class ArcadeProtocol
    {
        // A channel may contain multiple matchId-scoped rooms. Mutations other than
        // create require matchId. Snapshot defaults to the caller's own room or idle.
        // Replies/events include a channel-local rooms[] directory and serverNowMs;
        // arcade remains the selected/changed room for backwards-compatible parsing.
        public const string Command = "ARCADE";
        public const string Event = "ARCADE_EVENT";
        public const int MaxPlayers = 16;
        public const int CountdownMs = 3000;
        public const int PodiumMs = 10000;
        public const int BoardWidth = 9;
        public const int BlockCount = BoardWidth * BoardWidth;
        public const int StepMs = 500;
        public const int WarningMs = 1000;

        /// <summary>Step 0..80 selects one unique block. uint xorshift32, descending Fisher-Yates.
        /// Tile index = z * 9 + x. First tile disappears at startAtMs + WarningMs.</summary>
        public static int BlockAtStep(int seed, int step)
        {
            if (step < 0 || step >= BlockCount) throw new ArgumentOutOfRangeException(nameof(step));
            int[] blocks = new int[BlockCount];
            for (int i = 0; i < blocks.Length; i++) blocks[i] = i;
            uint state = unchecked((uint)seed);
            if (state == 0) state = 0x6D2B79F5u;
            for (int i = blocks.Length - 1; i > 0; i--)
            {
                state ^= state << 13; state ^= state >> 17; state ^= state << 5;
                int j = (int)(state % (uint)(i + 1));
                int swap = blocks[i]; blocks[i] = blocks[j]; blocks[j] = swap;
            }
            return blocks[step];
        }
    }
}
