using LabelPrinter.Printing;
using LabelPrinter.Services;

namespace LabelPrinter;

/// <summary>PortBusy = another program holds 13528; Failed = could not listen for another reason (see CainiaoBindError).</summary>
public enum CainiaoServiceState { Disabled, Listening, PortBusy, Failed }

public sealed class PrintHostService : IDisposable
{
    private AppConfig _config = null!;
    private PrintModel? _printModel;
    private readonly List<RestPrintListener> _restListeners = new();
    private LodopCompatListener? _lodopCompatListener;
    private CainiaoCompatListener? _cainiaoListener;

    public event Action<string>? LogMessage;

    public IReadOnlyList<int> LodopBoundPorts => _lodopCompatListener?.BoundPorts ?? Array.Empty<int>();

    // Owned here, not by the listeners: Save && Apply rebuilds them, and the counts must survive that.
    private readonly LodopRequestStats _lodopStats = new();
    private readonly CainiaoRequestStats _cainiaoStats = new();
    private readonly CainiaoPrintHistory _cainiaoHistory = new();

    public LodopRequestSnapshot? LodopRequestStats => _lodopCompatListener is null ? null : _lodopStats.Snapshot();

    public CainiaoRequestSnapshot? CainiaoRequestStats => _cainiaoListener is null ? null : _cainiaoStats.Snapshot();

    public CainiaoServiceState CainiaoState =>
        _cainiaoListener is null ? CainiaoServiceState.Disabled
        : _cainiaoListener.IsListening ? CainiaoServiceState.Listening
        : _cainiaoListener.PortInUse ? CainiaoServiceState.PortBusy
        : CainiaoServiceState.Failed;

    public string? CainiaoBindError => _cainiaoListener?.BindError;

    /// <summary>See <see cref="CainiaoCompatListener.TryGetOutcome"/>; false when 魔方 compat is off.</summary>
    public bool TryGetCainiaoOutcome(string taskId, out string? failReason) =>
        _cainiaoHistory.TryGetOutcome(taskId, out failReason);

    public void Start(AppConfig config)
    {
        Stop();
        _config = config;
        _printModel = new PrintModel();
        void Log(string msg) => LogMessage?.Invoke(msg);

        foreach (var format in _config.LabelFormats.Where(f => f.Enabled))
        {
            var listener = new RestPrintListener(format, _config.AllowLanAccess, _printModel, Log);
            listener.Start();
            _restListeners.Add(listener);
        }

        // MZL (http://*.shipswithus.com) and 魔方 (http://b.fbdshipping.com) are plain-http
        // pages talking to localhost; Chrome/Edge block that unless the origin is allowed.
        if (_config.LodopCompat.Enabled || _config.CainiaoCompat.Enabled)
            BrowserLocalAccessPolicy.TryApply(Log);

        if (_config.LodopCompat.Enabled)
        {
            _lodopCompatListener = new LodopCompatListener(_config.LodopCompat, _printModel, Log, _lodopStats);
            _lodopCompatListener.Start();
        }

        if (_config.CainiaoCompat.Enabled)
        {
            _cainiaoListener = new CainiaoCompatListener(_config.CainiaoCompat, Log, _cainiaoStats, history: _cainiaoHistory);
            _cainiaoListener.Start();
        }
        else if (_config.CainiaoAutoOffReason is { } found)
        {
            Log($"魔方-compat: left off because a Cainiao print component is installed ({found}); " +
                "port 13528 stays with it. To print 魔方 through LabelPrinter, uninstall it and tick 魔方 in Settings.");
        }

        var ports = string.Join(", ", _config.LabelFormats.Where(f => f.Enabled).Select(f => $"{f.Size}:{f.Port}"));
        var lodopStatus = !_config.LodopCompat.Enabled
            ? "off"
            : _lodopCompatListener!.BoundPorts.Count > 0
                ? string.Join("+", _lodopCompatListener.BoundPorts)
                : "FAILED (see log above)";
        var cainiaoStatus = CainiaoState switch
        {
            CainiaoServiceState.Disabled => "off",
            CainiaoServiceState.Listening => CainiaoCompatListener.DefaultPort.ToString(),
            _ => "FAILED (see log above)"
        };
        LogMessage?.Invoke($"Running. Ports: {ports}. Lodop-compat: {lodopStatus}. 魔方-compat: {cainiaoStatus}.");
    }

    public void Restart(AppConfig config) => Start(config);

    public void Stop()
    {
        foreach (var listener in _restListeners)
            listener.Dispose();
        _restListeners.Clear();

        _lodopCompatListener?.Dispose();
        _lodopCompatListener = null;

        _cainiaoListener?.Dispose();
        _cainiaoListener = null;

        _printModel = null;
    }

    public void Dispose() => Stop();
}
