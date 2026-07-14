using System;
using System.Runtime.InteropServices;
using KcpSyncCore.Math;

namespace KcpSyncCore.Protocol
{
    [Flags]
    public enum InputButtons : byte
    {
        None = 0,
        Jump = 1 << 0,
        Fire = 1 << 1
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct PlayerInput
    {
        public uint Tick;
        public short MoveX;
        public short MoveY;
        public byte Buttons;

        public PlayerInput(uint tick, short moveX, short moveY, byte buttons)
        {
            Tick = tick;
            MoveX = moveX;
            MoveY = moveY;
            Buttons = buttons;
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct EntityState
    {
        public FpVector2 Position;
        public FpVector2 Velocity;
        public Fp Height;
        public Fp VerticalVelocity;
        public Fp Facing;
        public uint Tick;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct WorldSnapshot
    {
        public uint Sequence;
        public uint LastProcessedInputTick;
        public EntityState Player;
        public FpVector2 TargetPosition;
        public uint LastHitTick;
        public int HitCount;
    }
}
