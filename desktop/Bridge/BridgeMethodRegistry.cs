using System.Text.Json;

namespace StreamBridge.Desktop.Bridge;

internal sealed class BridgeMethodRegistry
{
    private readonly Dictionary<string, Func<JsonElement, CancellationToken, ValueTask<object?>>> methods =
        new(StringComparer.Ordinal);

    public string[] Capabilities => methods.Keys.ToArray();

    public void Register(string name, Func<JsonElement, CancellationToken, ValueTask<object?>> handler)
    {
        methods.Add(name, handler);
    }

    public ValueTask<object?> InvokeAsync(string name, JsonElement parameters, CancellationToken cancellation)
    {
        if (!methods.TryGetValue(name, out var handler))
            throw new BridgeException("METHOD_NOT_FOUND", "Método não encontrado.");

        return handler(parameters, cancellation);
    }
}

internal sealed class BridgeException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
