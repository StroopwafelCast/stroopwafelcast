using Microsoft.AspNetCore.DataProtection;
using StroopwafelCast.Core.Configuration;

namespace StroopwafelCast.Api.Legacy;

/// <summary>
/// Data protection as the app set it up before 0.9.0: the same key folder under the old application name. Only reads
/// what was made then; it never makes keys.
/// </summary>
public sealed class LegacyDataProtection(StroopwafelCastPaths paths)
{
    private readonly Lazy<IDataProtectionProvider> _provider = new(() => DataProtectionProvider.Create(
        new DirectoryInfo(paths.KeysDir),
        b => b.SetApplicationName(LegacyNames.ApplicationName).DisableAutomaticKeyGeneration()));

    public IDataProtector Protector(string purpose, params string[] subPurposes) => _provider.Value.CreateProtector(purpose, subPurposes);
}
