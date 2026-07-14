namespace KcpSyncCore.Sync
{
    /// <summary>
    /// 将 60Hz 逻辑 Tick 无漂移地转换为整数毫秒。输出序列为 16/17/17ms，
    /// 每 60 个 Tick 的累计时间严格等于 1000ms。
    /// </summary>
    internal sealed class FixedRateNetworkClock
    {
        private const int LogicTicksPerSecond = 60;
        private const int MillisecondsPerSecond = 1000;

        private int _millisecondRemainder;

        public int NextElapsedMilliseconds()
        {
            _millisecondRemainder += MillisecondsPerSecond;
            int elapsedMilliseconds = _millisecondRemainder / LogicTicksPerSecond;
            _millisecondRemainder %= LogicTicksPerSecond;
            return elapsedMilliseconds;
        }
    }
}
