using System.Reflection;
using System.Text.RegularExpressions;

namespace AgentTasktrayViewer.Core;

public static class ProductVersion
{
    public static string Current => Normalize(typeof(ProductVersion).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0]);

    public static string Normalize(string value)
    {
        if (!Regex.IsMatch(value, @"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(\.(0|[1-9]\d*))?$"))
            throw new ArgumentException("製品版は数値3成分または4成分で指定してください。", nameof(value));
        var parts = value.Split('.');
        if (parts.Any(part => !int.TryParse(part, out int number) || number > ushort.MaxValue))
            throw new ArgumentOutOfRangeException(nameof(value), "MSIXの各成分は0～65535です。");
        return value;
    }
}
