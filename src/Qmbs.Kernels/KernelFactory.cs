namespace Qmbs.Kernels;

public enum KernelPreference
{
    /// <summary>Native if it loads, otherwise managed.</summary>
    Auto,
    Managed,
    Native,
}

public static class KernelFactory
{
    private static readonly Lazy<(NativeKernel? Kernel, string? Error)> Native = new(() =>
    {
        var k = NativeKernel.TryCreate(out string? error);
        return (k, error);
    });

    /// <summary>Why the native kernel is unavailable, or null if it loaded.</summary>
    public static string? NativeUnavailableReason => Native.Value.Error;

    public static bool NativeAvailable => Native.Value.Kernel is not null;

    public static IMbsKernel Create(KernelPreference preference = KernelPreference.Auto) => preference switch
    {
        KernelPreference.Managed => ManagedKernel.Instance,
        KernelPreference.Native => Native.Value.Kernel
            ?? throw new InvalidOperationException($"Native kernel unavailable: {Native.Value.Error}. Build it with scripts/build.sh."),
        _ => (IMbsKernel?)Native.Value.Kernel ?? ManagedKernel.Instance,
    };
}
