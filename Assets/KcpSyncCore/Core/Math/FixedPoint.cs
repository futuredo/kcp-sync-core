using System;

namespace KcpSyncCore.Math
{
    /// <summary>
    /// 有符号 Q16.16 定点数：精度约为 1/65536，可表示范围约为 [-32768, 32768)。
    /// 运算先扩展到 64 位再饱和到 int，越界时钳制而非回绕，以免溢出把位置瞬间翻转并扩散成难定位的失同步。
    /// </summary>
    public readonly struct Fp : IEquatable<Fp>, IComparable<Fp>
    {
        public const int FractionalBits = 16;
        public const int OneRaw = 1 << FractionalBits;
        public readonly int Raw;

        public static readonly Fp Zero = new Fp(0);
        public static readonly Fp One = new Fp(OneRaw);
        public static readonly Fp Epsilon = new Fp(1);
        public static readonly Fp MinValue = new Fp(int.MinValue);
        public static readonly Fp MaxValue = new Fp(int.MaxValue);

        private Fp(int raw)
        {
            Raw = raw;
        }

        public static Fp FromRaw(int raw) => new Fp(raw);
        public static Fp FromInt(int value) => new Fp(Saturate((long)value << FractionalBits));

        public static Fp FromRatio(long numerator, long denominator)
        {
            if (denominator == 0)
            {
                throw new DivideByZeroException();
            }

            // C# 整数除法向零截断；这里把该规则作为确定性协议的一部分，不做平台相关的浮点舍入。
            long scaled = (numerator << FractionalBits) / denominator;
            return new Fp(Saturate(scaled));
        }

        /// <summary>
        /// 仅允许出现在输入/表现边界；权威 Tick 内不从 float 构造。
        /// 中点使用 AwayFromZero，明确消除默认银行家舍入带来的直觉差异。
        /// </summary>
        public static Fp FromFloat(float value)
        {
            double scaled = System.Math.Round(value * OneRaw, MidpointRounding.AwayFromZero);
            if (scaled >= int.MaxValue) return MaxValue;
            if (scaled <= int.MinValue) return MinValue;
            return new Fp((int)scaled);
        }

        public float ToFloat() => Raw / (float)OneRaw;
        public int CompareTo(Fp other) => Raw.CompareTo(other.Raw);
        public bool Equals(Fp other) => Raw == other.Raw;
        public override bool Equals(object obj) => obj is Fp other && Equals(other);
        public override int GetHashCode() => Raw;
        public override string ToString() => ToFloat().ToString("0.####");

        public static Fp Abs(Fp value) => value.Raw == int.MinValue ? MaxValue : new Fp(System.Math.Abs(value.Raw));
        public static Fp Min(Fp left, Fp right) => left.Raw <= right.Raw ? left : right;
        public static Fp Max(Fp left, Fp right) => left.Raw >= right.Raw ? left : right;
        public static Fp Clamp(Fp value, Fp minimum, Fp maximum) => value < minimum ? minimum : value > maximum ? maximum : value;

        public static Fp MoveTowards(Fp current, Fp target, Fp maximumDelta)
        {
            Fp delta = target - current;
            if (Abs(delta) <= maximumDelta)
            {
                return target;
            }

            return current + (delta.Raw < 0 ? -Abs(maximumDelta) : Abs(maximumDelta));
        }

        public static Fp Lerp(Fp from, Fp to, Fp alpha) => from + (to - from) * alpha;

        /// <summary>
        /// 在 [-180, 180] 表示域内沿最短圆弧插值角度。全程只使用整数 Raw，避免快照表现层
        /// 从 180 度到 -135 度时错误地绕行 315 度，也不把浮点取模带入可复现状态采样。
        /// </summary>
        public static Fp LerpAngleDegrees(Fp from, Fp to, Fp alpha)
        {
            alpha = Clamp(alpha, Zero, One);
            long fullTurnRaw = (long)360 << FractionalBits;
            long halfTurnRaw = (long)180 << FractionalBits;
            long deltaRaw = ((long)to.Raw - from.Raw) % fullTurnRaw;
            if (deltaRaw > halfTurnRaw)
            {
                deltaRaw -= fullTurnRaw;
            }
            else if (deltaRaw < -halfTurnRaw)
            {
                deltaRaw += fullTurnRaw;
            }

            long resultRaw = from.Raw + ((deltaRaw * alpha.Raw) >> FractionalBits);
            if (resultRaw > halfTurnRaw)
            {
                resultRaw -= fullTurnRaw;
            }
            else if (resultRaw < -halfTurnRaw)
            {
                resultRaw += fullTurnRaw;
            }

            return FromRaw(Saturate(resultRaw));
        }

        public static Fp Sqrt(Fp value)
        {
            if (value.Raw < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            if (value.Raw == 0)
            {
                return Zero;
            }

            ulong radicand = (ulong)(uint)value.Raw << FractionalBits;
            return FromRaw((int)IntegerSqrt(radicand));
        }

        public static Fp operator +(Fp left, Fp right) => new Fp(Saturate((long)left.Raw + right.Raw));
        public static Fp operator -(Fp left, Fp right) => new Fp(Saturate((long)left.Raw - right.Raw));
        public static Fp operator -(Fp value) => value.Raw == int.MinValue ? MaxValue : new Fp(-value.Raw);
        // 乘法丢弃低 16 位；算术右移使负数朝负无穷截断。该偏差固定且可复现，不应与除法的向零规则混淆。
        public static Fp operator *(Fp left, Fp right) => new Fp(Saturate(((long)left.Raw * right.Raw) >> FractionalBits));

        public static Fp operator /(Fp left, Fp right)
        {
            if (right.Raw == 0)
            {
                throw new DivideByZeroException();
            }

            // 先左移保留 16 位小数，再按 C# 整数除法向零截断；最终统一走饱和保护。
            return new Fp(Saturate(((long)left.Raw << FractionalBits) / right.Raw));
        }

        public static bool operator ==(Fp left, Fp right) => left.Raw == right.Raw;
        public static bool operator !=(Fp left, Fp right) => left.Raw != right.Raw;
        public static bool operator <(Fp left, Fp right) => left.Raw < right.Raw;
        public static bool operator >(Fp left, Fp right) => left.Raw > right.Raw;
        public static bool operator <=(Fp left, Fp right) => left.Raw <= right.Raw;
        public static bool operator >=(Fp left, Fp right) => left.Raw >= right.Raw;

        private static int Saturate(long value)
        {
            if (value > int.MaxValue) return int.MaxValue;
            if (value < int.MinValue) return int.MinValue;
            return (int)value;
        }

        private static ulong IntegerSqrt(ulong value)
        {
            // 纯整数逐位平方根，避免 System.Math.Sqrt 把平台浮点差异带入权威状态。
            ulong result = 0;
            ulong bit = 1UL << 62;
            while (bit > value) bit >>= 2;
            while (bit != 0)
            {
                if (value >= result + bit)
                {
                    value -= result + bit;
                    result = (result >> 1) + bit;
                }
                else
                {
                    result >>= 1;
                }

                bit >>= 2;
            }

            return result;
        }
    }

    /// <summary>Two dimensional deterministic vector; Y maps to Unity world Z at the presentation boundary.</summary>
    public readonly struct FpVector2 : IEquatable<FpVector2>
    {
        public readonly Fp X;
        public readonly Fp Y;
        public static readonly FpVector2 Zero = new FpVector2(Fp.Zero, Fp.Zero);

        public FpVector2(Fp x, Fp y)
        {
            X = x;
            Y = y;
        }

        public Fp LengthSquared => X * X + Y * Y;
        public Fp Length => Fp.Sqrt(LengthSquared);

        public bool Equals(FpVector2 other) => X == other.X && Y == other.Y;
        public override bool Equals(object obj) => obj is FpVector2 other && Equals(other);
        public override int GetHashCode() => unchecked((X.Raw * 397) ^ Y.Raw);
        public override string ToString() => $"({X}, {Y})";

        public static FpVector2 ClampMagnitude(FpVector2 value, Fp maximumLength)
        {
            Fp maximumSquared = maximumLength * maximumLength;
            Fp lengthSquared = value.LengthSquared;
            if (lengthSquared <= maximumSquared || lengthSquared <= Fp.Zero)
            {
                return value;
            }

            Fp length = Fp.Sqrt(lengthSquared);
            return value * (maximumLength / length);
        }

        public static FpVector2 MoveTowards(FpVector2 current, FpVector2 target, Fp maximumDelta)
        {
            FpVector2 delta = target - current;
            Fp distanceSquared = delta.LengthSquared;
            if (distanceSquared <= maximumDelta * maximumDelta || distanceSquared <= Fp.Zero)
            {
                return target;
            }

            Fp distance = Fp.Sqrt(distanceSquared);
            return current + delta * (maximumDelta / distance);
        }

        public static Fp Distance(FpVector2 left, FpVector2 right) => (left - right).Length;
        public static FpVector2 Lerp(FpVector2 from, FpVector2 to, Fp alpha) => from + (to - from) * alpha;

        /// <summary>
        /// 确定性的八方向朝向，0 度指向正 Y（表现层的世界 Z）。
        /// 用固定阈值分区替代 atan2；牺牲连续角度，换取客户端与服务端逐位一致。
        /// </summary>
        public static Fp AngleDegrees(FpVector2 direction)
        {
            Fp absX = Fp.Abs(direction.X);
            Fp absY = Fp.Abs(direction.Y);
            if (absX <= Fp.Epsilon && absY <= Fp.Epsilon) return Fp.Zero;

            int angle;
            if (absX > absY * Fp.FromInt(2))
            {
                angle = direction.X.Raw >= 0 ? 90 : -90;
            }
            else if (absY > absX * Fp.FromInt(2))
            {
                angle = direction.Y.Raw >= 0 ? 0 : 180;
            }
            else if (direction.Y.Raw >= 0)
            {
                angle = direction.X.Raw >= 0 ? 45 : -45;
            }
            else
            {
                angle = direction.X.Raw >= 0 ? 135 : -135;
            }

            return Fp.FromInt(angle);
        }

        public static FpVector2 operator +(FpVector2 left, FpVector2 right) => new FpVector2(left.X + right.X, left.Y + right.Y);
        public static FpVector2 operator -(FpVector2 left, FpVector2 right) => new FpVector2(left.X - right.X, left.Y - right.Y);
        public static FpVector2 operator -(FpVector2 value) => new FpVector2(-value.X, -value.Y);
        public static FpVector2 operator *(FpVector2 value, Fp scalar) => new FpVector2(value.X * scalar, value.Y * scalar);
        public static FpVector2 operator *(Fp scalar, FpVector2 value) => value * scalar;
        public static FpVector2 operator /(FpVector2 value, Fp scalar) => new FpVector2(value.X / scalar, value.Y / scalar);
        public static bool operator ==(FpVector2 left, FpVector2 right) => left.Equals(right);
        public static bool operator !=(FpVector2 left, FpVector2 right) => !left.Equals(right);
    }
}
