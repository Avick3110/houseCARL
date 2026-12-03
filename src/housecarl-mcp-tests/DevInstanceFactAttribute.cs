using Xunit;

namespace HousecarlMcpTests;

/// <summary>A fact that reads the dev MO2 instance named by <c>HOUSECARL_DEV_INSTANCE</c>, read only, and reports as
/// skipped when it is unset, absent, or a release-diff stage is open (an <c>rd2_*</c> mod folder).</summary>
public sealed class DevInstanceFactAttribute : FactAttribute
{
    /// <summary>The dev instance's folder, or null when unset.</summary>
    public static string? Instance => Environment.GetEnvironmentVariable("HOUSECARL_DEV_INSTANCE") is { Length: > 0 } set ? set : null;

    public DevInstanceFactAttribute()
    {
        if (Instance is not { } dir) Skip = "HOUSECARL_DEV_INSTANCE is unset; set it to the dev MO2 instance folder to run this.";
        else if (!Directory.Exists(Path.Combine(dir, "mods"))) Skip = $"No MO2 instance at '{dir}' (HOUSECARL_DEV_INSTANCE).";
        else if (Directory.EnumerateDirectories(Path.Combine(dir, "mods")).Any(d => Path.GetFileName(d).StartsWith("rd2_", StringComparison.OrdinalIgnoreCase)
                                                                                    || Path.GetFileName(d).StartsWith("houseCARL - rd2_", StringComparison.OrdinalIgnoreCase)))
            Skip = $"A release-diff stage is open in '{dir}' (an rd2_* mod folder); run again once it is gone.";
    }
}
