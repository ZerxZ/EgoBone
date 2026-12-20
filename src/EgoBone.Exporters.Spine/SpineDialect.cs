namespace EgoBone.Exporters.Spine;

public enum SpineDialect
{
    V3_8,
    V4_1,
    V4_2,
    V4_3
}

public static class SpineDialectExtensions
{
    public static string ToVersionString(this SpineDialect dialect) => dialect switch
    {
        SpineDialect.V3_8 => "3.8.99",
        SpineDialect.V4_1 => "4.1.24",
        SpineDialect.V4_2 => "4.2.43",
        SpineDialect.V4_3 => "4.3.00",
        _ => throw new ArgumentOutOfRangeException(nameof(dialect), dialect, "Unsupported Spine dialect.")
    };

    public static SpineDialect ParseDialect(string version) => version.Trim() switch
    {
        "3.8" or "3.8.99" or "v3.8" or "V3_8" => SpineDialect.V3_8,
        "4.1" or "4.1.24" or "v4.1" or "V4_1" => SpineDialect.V4_1,
        "4.2" or "4.2.43" or "v4.2" or "V4_2" => SpineDialect.V4_2,
        "4.3" or "4.3.00" or "v4.3" or "V4_3" => SpineDialect.V4_3,
        _ => throw new ArgumentException($"Unsupported Spine version '{version}'. Expected 3.8, 4.1, 4.2, or 4.3.", nameof(version))
    };
}
