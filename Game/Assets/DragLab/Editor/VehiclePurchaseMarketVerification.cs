using DragLab.Runtime;

namespace DragLab.Editor
{
    /// <summary>Batch Editor entrypoint for detached seeded vehicle market checks.</summary>
    public static class VehiclePurchaseMarketVerification
    {
        public static void Run() => VehiclePurchaseMarketChecks.Run();
    }
}
