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
        /// <summary>该实体状态最后执行的玩家输入 Tick；世界时间由 WorldSnapshot.ServerWorldTick 单独携带。</summary>
        public uint Tick;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct WorldSnapshot
    {
        public uint Sequence;
        /// <summary>权威世界的固定逻辑 Tick，与任何单个玩家的输入确认进度相互独立。</summary>
        public uint ServerWorldTick;
        /// <summary>该玩家最后一个已按顺序执行的输入 Tick，仅用于输入确认与预测重演。</summary>
        public uint LastProcessedInputTick;
        public EntityState Player;
        public FpVector2 TargetPosition;
        public uint LastHitTick;
        public int HitCount;
    }
}
