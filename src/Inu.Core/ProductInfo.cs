using System.Reflection;

namespace Inu.Core;

/// <summary>What both front ends say about themselves, so `inu --version` and the window agree.</summary>
public static class ProductInfo
{
    public const string Name = "INU";

    /// <summary>The release version, e.g. <c>0.1.0</c>, from <c>Version</c> in Directory.Build.props.</summary>
    public static string Version { get; } =
        typeof(ProductInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "0.0.0";
}
