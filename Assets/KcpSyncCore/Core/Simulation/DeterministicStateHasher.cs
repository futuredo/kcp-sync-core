using KcpSyncCore.Protocol;

namespace KcpSyncCore.Simulation
{
    /// <summary>
    /// Platform-stable FNV-1a hash over raw simulation fields. Use it to compare replay output
    /// across Editor/Mono/IL2CPP and catch a deterministic divergence at the first bad tick.
    /// </summary>
    public static class DeterministicStateHasher
    {
        public const ulong OffsetBasis = 14695981039346656037UL;
        private const ulong Prime = 1099511628211UL;

        public static ulong Compute(in EntityState state)
        {
            ulong hash = OffsetBasis;
            hash = Append(hash, state.Position.X.Raw);
            hash = Append(hash, state.Position.Y.Raw);
            hash = Append(hash, state.Velocity.X.Raw);
            hash = Append(hash, state.Velocity.Y.Raw);
            hash = Append(hash, state.Height.Raw);
            hash = Append(hash, state.VerticalVelocity.Raw);
            hash = Append(hash, state.Facing.Raw);
            hash = Append(hash, state.Tick);
            return hash;
        }

        public static ulong AppendInput(ulong hash, in PlayerInput input)
        {
            hash = Append(hash, input.Tick);
            hash = Append(hash, input.MoveX);
            hash = Append(hash, input.MoveY);
            return AppendByte(hash, input.Buttons);
        }

        public static ulong AppendState(ulong rollingHash, in EntityState state)
        {
            ulong stateHash = Compute(in state);
            for (int shift = 0; shift < 64; shift += 8)
            {
                rollingHash = AppendByte(rollingHash, (byte)(stateHash >> shift));
            }

            return rollingHash;
        }

        private static ulong Append(ulong hash, int value)
        {
            return Append(hash, unchecked((uint)value));
        }

        private static ulong Append(ulong hash, short value)
        {
            ushort bits = unchecked((ushort)value);
            hash = AppendByte(hash, (byte)bits);
            return AppendByte(hash, (byte)(bits >> 8));
        }

        private static ulong Append(ulong hash, uint value)
        {
            hash = AppendByte(hash, (byte)value);
            hash = AppendByte(hash, (byte)(value >> 8));
            hash = AppendByte(hash, (byte)(value >> 16));
            return AppendByte(hash, (byte)(value >> 24));
        }

        private static ulong AppendByte(ulong hash, byte value)
        {
            return (hash ^ value) * Prime;
        }
    }
}
