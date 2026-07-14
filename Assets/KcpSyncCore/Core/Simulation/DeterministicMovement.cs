using KcpSyncCore.Math;
using KcpSyncCore.Protocol;

namespace KcpSyncCore.Simulation
{
    /// <summary>Unity/PhysX independent 60 Hz character motor shared by client and server.</summary>
    public static class DeterministicMovement
    {
        private static readonly Fp TickDelta = Fp.FromRatio(1, 60);
        private static readonly Fp MaxSpeed = Fp.FromRatio(11, 2);
        private static readonly Fp Acceleration = Fp.FromInt(24);
        private static readonly Fp Gravity = Fp.FromInt(-18);
        private static readonly Fp JumpSpeed = Fp.FromInt(7);
        private static readonly Fp ArenaX = Fp.FromInt(11);
        private static readonly Fp ArenaY = Fp.FromRatio(11, 5);

        public static void Step(ref EntityState state, in PlayerInput input)
        {
            FpVector2 move = new FpVector2(
                Fp.FromRatio(input.MoveX, short.MaxValue),
                Fp.FromRatio(input.MoveY, short.MaxValue));
            move = FpVector2.ClampMagnitude(move, Fp.One);

            FpVector2 desiredVelocity = move * MaxSpeed;
            state.Velocity = FpVector2.MoveTowards(state.Velocity, desiredVelocity, Acceleration * TickDelta);
            state.Position += state.Velocity * TickDelta;

            if (move.LengthSquared > Fp.FromRatio(1, 10000))
            {
                state.Facing = FpVector2.AngleDegrees(move);
            }

            bool grounded = state.Height <= Fp.Zero;
            if (grounded)
            {
                state.Height = Fp.Zero;
                if (state.VerticalVelocity < Fp.Zero)
                {
                    state.VerticalVelocity = Fp.Zero;
                }

                if ((input.Buttons & (byte)InputButtons.Jump) != 0)
                {
                    state.VerticalVelocity = JumpSpeed;
                }
            }

            state.VerticalVelocity += Gravity * TickDelta;
            state.Height += state.VerticalVelocity * TickDelta;
            if (state.Height < Fp.Zero)
            {
                state.Height = Fp.Zero;
                state.VerticalVelocity = Fp.Zero;
            }

            Fp clampedX = Fp.Clamp(state.Position.X, -ArenaX, ArenaX);
            Fp clampedY = Fp.Clamp(state.Position.Y, -ArenaY, ArenaY);
            if (clampedX != state.Position.X)
            {
                state.Velocity = new FpVector2(Fp.Zero, state.Velocity.Y);
            }
            if (clampedY != state.Position.Y)
            {
                state.Velocity = new FpVector2(state.Velocity.X, Fp.Zero);
            }

            state.Position = new FpVector2(clampedX, clampedY);
            state.Tick = input.Tick;
        }
    }

    public static class DeterministicTarget
    {
        private static readonly Fp TargetDepth = Fp.FromRatio(7, 4);

        /// <summary>Integer triangle wave. No trigonometry or floating-point state enters the simulation.</summary>
        public static FpVector2 Sample(uint tick)
        {
            int phase = (int)(tick % 360u);
            int triangle = phase < 180 ? phase : 360 - phase;
            Fp x = Fp.FromRatio(triangle - 90, 15);
            return new FpVector2(x, TargetDepth);
        }
    }
}
