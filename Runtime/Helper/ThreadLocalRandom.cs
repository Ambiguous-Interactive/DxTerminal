namespace WallstopStudios.DxCommandTerminal.Helper
{
    using System;
    using System.Threading;

    internal static class ThreadLocalRandom
    {
        internal static Random Instance
        {
            get { return LocalInstance.Value; }
        }

        internal static readonly ThreadLocal<Random> LocalInstance = new(() =>
        {
            return new Random();
        });
    }
}
