using System.Reflection;
using System.Text.Json;

namespace StreamBridge.Desktop.Bridge;

internal sealed class AppInfoHandler(BridgeMethodRegistry registry, Func<string> webOrigin)
{
    public const int ProtocolVersion = 1;

    internal static readonly string Version = typeof(AppInfoHandler).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(AppInfoHandler).Assembly.GetName().Version!.ToString(3);

    public object GetInfo() => new
    {
        name = "StreamBridge",
        version = Version,
        protocolVersion = ProtocolVersion,
        webOrigin = webOrigin(),
        platform = "windows",
        capabilities = registry.Capabilities
    };

    public void RegisterMethods()
    {
        registry.Register("app.getInfo", (parameters, _) =>
        {
            RequireNoParameters(parameters);
            return ValueTask.FromResult<object?>(GetInfo());
        });
        registry.Register("app.ping", (parameters, _) =>
        {
            RequireNoParameters(parameters);
            return ValueTask.FromResult<object?>(new { pong = true });
        });
#if DEBUG
        registry.Register("example.echo", (parameters, _) => ValueTask.FromResult<object?>(parameters));
#endif
    }

    internal static void RequireNoParameters(JsonElement parameters)
    {
        if (parameters.EnumerateObject().Any())
            throw new BridgeException("INVALID_PARAMS", "Este método não aceita parâmetros.");
    }
}
