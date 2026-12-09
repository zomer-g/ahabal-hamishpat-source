using System.Text.Json;

namespace Ahabal.Core.Storage;

/// <summary>What a local consumer needs in order to find this application's read surface.</summary>
/// <param name="Enabled">Always true in a file that exists; the file is deleted otherwise.</param>
/// <param name="Port">The fixed loopback port the read surface is listening on.</param>
/// <param name="App">Which application wrote this, for a consumer reading several.</param>
/// <param name="ApiVersion">The version of <c>/api/local/v1</c> behind that port.</param>
public sealed record LocalApiDescriptor(bool Enabled, int Port, string App, int ApiVersion);

/// <summary>
/// The one file another process on this machine may read to find the local API.
/// </summary>
/// <remarks>
/// Plain JSON, unlike everything else this application writes, because its entire purpose
/// is to be read by something that is not this application and holds none of its keys.
///
/// It carries the port and nothing else. **The token is deliberately not in it**: a
/// discovery file is world-readable by anything running as this user, and a key sitting in
/// one is a key handed to every process on the machine — which is precisely the situation
/// the token exists to prevent. The lawyer copies the key out of the settings screen into
/// the consumer, once, the way any API key is issued.
///
/// It is removed when the feature is switched off and when the application shuts down, so
/// a stale file never advertises a port nothing is listening on.
/// </remarks>
public static class LocalApiDiscovery
{
    public static string FilePath => Path.Combine(AppPaths.Root, "local-api.json");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>Advertises a listening port.</summary>
    public static void Write(int port)
    {
        Directory.CreateDirectory(AppPaths.Root);

        File.WriteAllText(
            FilePath,
            JsonSerializer.Serialize(new LocalApiDescriptor(true, port, "ahabal", 1), Json));
    }

    /// <summary>Withdraws the advertisement. Safe to call when there is nothing to remove.</summary>
    public static void Remove()
    {
        try
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
        }
        catch (IOException)
        {
            // A consumer holding the file open is not a reason to fail a shutdown or a
            // settings save. The port check on the consumer's side is what settles it.
        }
    }

    /// <summary>What the file says, or null when there is none.</summary>
    public static LocalApiDescriptor? Read()
    {
        if (!File.Exists(FilePath)) return null;

        try
        {
            return JsonSerializer.Deserialize<LocalApiDescriptor>(File.ReadAllText(FilePath), Json);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }
}
