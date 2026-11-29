namespace Aspire.Hosting;

/// <summary>
/// Synthetic credential of the simulator. The predefined ones exist in the default seed; create others when using
/// a custom seed. Never use a real credential.
/// </summary>
/// <param name="ClientId">The OAuth client id.</param>
/// <param name="ClientSecret">The OAuth client secret.</param>
public sealed record BeyondTrustLiteClient(string ClientId, string ClientSecret)
{
    /// <summary>User Accounts Management and Secrets Safe with full control; administrator.</summary>
    public static BeyondTrustLiteClient Provisioner { get; } = new("lite-provisioner", "lite-secret-provisioner");

    /// <summary>Secrets Safe with full control, restricted to the <c>ci-*</c> safes.</summary>
    public static BeyondTrustLiteClient Operator { get; } = new("lite-operator", "lite-secret-operator");

    /// <summary>Reads a single safe.</summary>
    public static BeyondTrustLiteClient ReadOnly { get; } = new("lite-readonly", "lite-secret-readonly");

    /// <summary>Has no group, so it fails to authenticate.</summary>
    public static BeyondTrustLiteClient NoGroup { get; } = new("lite-no-group", "lite-secret-no-group");
}
