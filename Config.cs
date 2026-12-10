using LabelPrinter.Services;
using System.Drawing.Printing;
using System.Text.Json;
using System.Text.Json.Serialization;
using LabelPrinter.Printing;
using Microsoft.Extensions.Configuration;

namespace LabelPrinter;

public sealed class AppConfig
{
    // --- Global settings (persisted) ---
    // The RMA WebSocket client (LabelPrinterUrl / EnableWebSocket / ReconnectDelaySeconds /
    // WebSocketConnectTimeoutSeconds) was removed in v1.2.0; those keys in an old
    // appsettings.json have no matching property, so Bind() ignores them and Save() drops them.
    public bool AllowLanAccess { get; set; }
    // First-run default: on. Existing appsettings.json values are preserved on upgrade.
    public bool RunAtStartup { get; set; } = true;
    public string Language { get; set; } = "zh"; // "zh" or "en"

    public List<LabelFormat> LabelFormats { get; set; } = new();
    public LodopCompatConfig LodopCompat { get; set; } = new();
    public CainiaoCompatConfig CainiaoCompat { get; set; } = new();

    // --- Legacy fields: only read for migration, never written by Save() ---
    public string PrinterName { get; set; } = "";
    public string PrinterAlias { get; set; } = "";
    public bool UseLptPrinter { get; set; }
    public string LptPort { get; set; } = "LPT1";
    public string RestListenPrefix { get; set; } = "";
    public bool EnableRestEndpoint { get; set; } = true;

    /// <summary>
    /// Size rows for a brand-new install: present in the UI but disabled. MZL compat is
    /// the path that starts enabled (see <see cref="CreateFirstRunDefaults"/>).
    /// </summary>
    public static List<LabelFormat> CreateDefaultFormats() => new()
    {
        new LabelFormat { Size = "4x2", Alias = "4x2", Port = 48210, PrintType = LabelPrintType.Epl, Enabled = false },
        new LabelFormat { Size = "4x3", Alias = "4x3", Port = 48211, PrintType = LabelPrintType.Epl, Enabled = false },
        new LabelFormat { Size = "4x6", Alias = "4x6", Port = 48212, PrintType = LabelPrintType.Epl, Enabled = false, IsDefault = true }
    };

    /// <summary>
    /// Defaults used when there is no usable appsettings.json yet (corrupt/missing).
    /// Prefer a BIXOLON printer for MZL when one is installed.
    /// </summary>
    /// <param name="cainiaoComponents">A real Cainiao print component found on this PC (see
    /// <see cref="ApplyCainiaoDefault"/>); null = none.</param>
    public static AppConfig CreateFirstRunDefaults(
        IEnumerable<string>? installedPrinters = null, IReadOnlyCollection<string>? cainiaoComponents = null)
    {
        var printer = PickDefaultLodopPrinterName(installedPrinters);
        var config = new AppConfig
        {
            RunAtStartup = true,
            LabelFormats = CreateDefaultFormats(),
            LodopCompat = new LodopCompatConfig { Enabled = true, PrinterName = printer },
            CainiaoCompat = new CainiaoCompatConfig { PrinterName = printer }
        };
        config.ApplyCainiaoDefault(cainiaoComponents ?? Array.Empty<string>());
        return config;
    }

    /// <summary>
    /// Not persisted: set when this load left 魔方 compat off because a real Cainiao print
    /// component was found (names listed), so startup can say why.
    /// </summary>
    public string? CainiaoAutoOffReason { get; private set; }

    /// <summary>
    /// Decides 魔方 compat's default when appsettings.json does not say (fresh install, or an
    /// upgrade from a version without it): on, unless a real Cainiao print component is on this
    /// PC — taking ws://localhost:13528 at login would break the other sites that use it. The
    /// user can still tick it in Settings; an explicit value is never overridden.
    /// </summary>
    public void ApplyCainiaoDefault(IReadOnlyCollection<string> cainiaoComponents)
    {
        CainiaoCompat.Enabled = cainiaoComponents.Count == 0;
        CainiaoAutoOffReason = CainiaoCompat.Enabled ? null : string.Join(", ", cainiaoComponents);
    }

    /// <summary>
    /// Prefers any installed printer whose name contains "bixolon" (case-insensitive);
    /// otherwise the first installed printer; otherwise empty (user sets later).
    /// </summary>
    public static string PickDefaultLodopPrinterName(IEnumerable<string>? installedPrinters = null)
    {
        string? bixolon = null;
        string? first = null;
        foreach (var name in installedPrinters ?? EnumerateInstalledPrinters())
        {
            if (string.IsNullOrWhiteSpace(name))
                continue;
            first ??= name;
            if (name.Contains("bixolon", StringComparison.OrdinalIgnoreCase))
            {
                bixolon = name;
                break;
            }
        }

        return bixolon ?? first ?? "";
    }

    private static IEnumerable<string> EnumerateInstalledPrinters()
    {
        foreach (string name in PrinterSettings.InstalledPrinters)
            yield return name;
    }

    /// <summary>
    /// If MZL has no printer yet, fill one from the installed list. Returns true when
    /// the name changed (caller may persist). Does not change an already-set name.
    /// </summary>
    public bool EnsureLodopPrinterIfEmpty(IEnumerable<string>? installedPrinters = null)
    {
        if (!string.IsNullOrWhiteSpace(LodopCompat.PrinterName))
            return false;

        var picked = PickDefaultLodopPrinterName(installedPrinters);
        if (string.IsNullOrEmpty(picked))
            return false;

        LodopCompat.PrinterName = picked;
        return true;
    }

    /// <summary>
    /// If 魔方 compat has no printer yet (e.g. upgrading from a version without it), reuse
    /// the MZL printer, else the default pick. Returns true when the name changed.
    /// </summary>
    public bool EnsureCainiaoPrinterIfEmpty(IEnumerable<string>? installedPrinters = null)
    {
        if (!string.IsNullOrWhiteSpace(CainiaoCompat.PrinterName))
            return false;

        var picked = !string.IsNullOrWhiteSpace(LodopCompat.PrinterName)
            ? LodopCompat.PrinterName
            : PickDefaultLodopPrinterName(installedPrinters);
        if (string.IsNullOrEmpty(picked))
            return false;

        CainiaoCompat.PrinterName = picked;
        return true;
    }

    /// <summary>
    /// Ensures LabelFormats is populated. If empty (e.g. loading an old config file),
    /// seeds the three defaults and folds the legacy single-printer settings into the
    /// default (4x6) format.
    /// </summary>
    public void MigrateLegacy()
    {
        if (LabelFormats.Count > 0)
            return;

        LabelFormats = CreateDefaultFormats();
        var def = LabelFormats.Single(f => f.IsDefault);

        if (UseLptPrinter && !string.IsNullOrWhiteSpace(LptPort))
            def.PrinterName = LptPort.Trim();
        else if (!string.IsNullOrWhiteSpace(PrinterName))
            def.PrinterName = PrinterName.Trim();
    }

    /// <summary>
    /// Returns human-readable problems that should block a save, currently: two or more
    /// enabled formats sharing the same REST port (each needs its own port to listen).
    /// </summary>
    public List<string> ValidateFormats()
    {
        var errors = new List<string>();

        var dupePorts = LabelFormats
            .Where(f => f.Enabled)
            .GroupBy(f => f.Port)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key);

        foreach (var port in dupePorts)
        {
            var sizes = string.Join(", ", LabelFormats.Where(f => f.Enabled && f.Port == port).Select(f => f.Size));
            errors.Add($"端口 {port} 被多个启用的尺寸占用（{sizes}）。每个启用的尺寸需要不同的端口。");
        }

        if (CainiaoCompat.Enabled && CainiaoCompat.RouteA4Separately)
        {
            if (string.IsNullOrWhiteSpace(CainiaoCompat.A4PrinterName))
                errors.Add("已勾选「A4 单据单独分流」，但没有选择 A4 打印机。请选择 A4 打印机，或取消勾选。 / Route A4 separately is ticked but no A4 printer is selected.");
            else if (string.Equals(CainiaoCompat.A4PrinterName.Trim(), CainiaoCompat.PrinterName?.Trim(), StringComparison.OrdinalIgnoreCase))
                errors.Add("A4 打印机和魔方热敏打印机是同一台，A4 单据会打到热敏纸上。请选另一台 A4 打印机。 / The A4 printer is the same as the 魔方 thermal printer.");
        }

        return errors;
    }

    public static AppConfig Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        AppConfig config;
        try
        {
            if (!File.Exists(path))
            {
                // True first launch with no packaged config: MZL-only + startup + BIXOLON pick.
                config = CreateFirstRunDefaults(cainiaoComponents: CainiaoComponentDetector.Find());
                try { config.Save(); } catch { /* best-effort */ }
            }
            else
            {
                config = new AppConfig();
                var builder = new ConfigurationBuilder()
                    .SetBasePath(AppContext.BaseDirectory)
                    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false);

                var root = builder.Build();
                root.GetSection("LabelPrinter").Bind(config);
                config.MigrateLegacy();
                // v1.2.0 removed the RMA WebSocket client; say so once instead of going quiet.
                if (bool.TryParse(root["LabelPrinter:EnableWebSocket"], out var rmaWasOn) && rmaWasOn)
                    FileLog.Write($"WARNING: the RMA WebSocket client ({root["LabelPrinter:LabelPrinterUrl"]}) was enabled in appsettings.json " +
                                  "but was removed in v1.2.0 — RMA print messages are no longer received. Use the REST ports instead.");
                // Packaged template ships PrinterName=""; fill once so Settings isn't empty.
                // Lodop first: the 魔方 row falls back to whatever MZL ends up using.
                var lodopChanged = config.EnsureLodopPrinterIfEmpty();
                var cainiaoChanged = config.EnsureCainiaoPrinterIfEmpty();
                // The packaged template leaves CainiaoCompat.Enabled out on purpose: decide it here, once.
                var cainiaoDecided = root["LabelPrinter:CainiaoCompat:Enabled"] is null;
                if (cainiaoDecided)
                    config.ApplyCainiaoDefault(CainiaoComponentDetector.Find());
                if (lodopChanged || cainiaoChanged || cainiaoDecided)
                {
                    try { config.Save(); } catch { /* best-effort */ }
                }
            }
        }
        catch (Exception ex)
        {
            // A corrupt/half-written appsettings.json must not stop the app from starting.
            // Log it and fall back to first-run defaults; the user can re-save from Settings.
            FileLog.Write($"Config load failed, falling back to defaults: {ex.Message}");
            config = CreateFirstRunDefaults(cainiaoComponents: CainiaoComponentDetector.Find());
        }

        L.SetLanguage(L.Parse(config.Language));
        return config;
    }

    public void Save() => SaveTo(Path.Combine(AppContext.BaseDirectory, "appsettings.json"));

    internal void SaveTo(string path)
    {
        var root = new Dictionary<string, object>
        {
            ["LabelPrinter"] = new Dictionary<string, object?>
            {
                ["AllowLanAccess"] = AllowLanAccess,
                ["RunAtStartup"] = RunAtStartup,
                ["Language"] = Language,
                ["LabelFormats"] = LabelFormats.Select(f => new Dictionary<string, object?>
                {
                    ["Size"] = f.Size,
                    ["Alias"] = f.Alias,
                    ["PrinterName"] = f.PrinterName,
                    ["PrintType"] = f.PrintType.ToString(),
                    ["Port"] = f.Port,
                    ["Enabled"] = f.Enabled,
                    ["IsDefault"] = f.IsDefault
                }).ToList(),
                ["LodopCompat"] = new Dictionary<string, object?>
                {
                    ["Enabled"] = LodopCompat.Enabled,
                    ["PrinterName"] = LodopCompat.PrinterName
                },
                ["CainiaoCompat"] = new Dictionary<string, object?>
                {
                    ["Enabled"] = CainiaoCompat.Enabled,
                    ["PrinterName"] = CainiaoCompat.PrinterName,
                    ["PrintPreviews"] = CainiaoCompat.PrintPreviews,
                    ["RouteA4Separately"] = CainiaoCompat.RouteA4Separately,
                    ["A4PrinterName"] = CainiaoCompat.A4PrinterName,
                    // Only editable in appsettings.json: Save must keep it, not drop it.
                    ["AllowedOrigins"] = CainiaoCompat.AllowedOrigins
                }
            }
        };

        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };
        var json = JsonSerializer.Serialize(root, options);

        // Atomic write: serialize to a temp file first, then swap it into place. A crash
        // mid-write leaves the old (valid) file intact instead of a truncated one that
        // would fail to parse on next launch.
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>
/// Settings for the C-Lodop compatibility shim: no Size/Alias/PrintType/Port, since it
/// isn't one of the fixed label sizes — it's a single always-8000/18000 endpoint that
/// stands in for a real C-Lodop install so an existing caller (e.g. MZL) can print PDFs
/// through LabelPrinter without any change on its side. See Services/LodopCompatListener.
/// </summary>
public sealed class LodopCompatConfig
{
    // First-run / property default: on. Persisted appsettings values always win after Save.
    public bool Enabled { get; set; } = true;
    public string PrinterName { get; set; } = "";
}

/// <summary>
/// Settings for the 魔方 (b.fbdshipping.com) compatibility shim: LabelPrinter stands in for
/// the Cainiao print component on ws://localhost:13528. <see cref="PrinterName"/> is the
/// fallback when a print command names no printer (or one this PC doesn't have) and the
/// default reported to 魔方's printer dropdowns. See Services/CainiaoCompatListener.
/// </summary>
public sealed class CainiaoCompatConfig
{
    // When appsettings.json has no Enabled value, AppConfig.Load decides it once (on unless a
    // real Cainiao component is installed) and saves it; see AppConfig.ApplyCainiaoDefault.
    public bool Enabled { get; set; } = true;
    public string PrinterName { get; set; } = "";

    // 魔方's 一票一件 sends every label as preview=true; printing those straight away is what
    // operators expect. Turn off to only show the preview page (it still has a Print button).
    public bool PrintPreviews { get; set; } = true;

    // When enabled, A4-sized pages (e.g. pick lists, A4 packing slips, UPC sheets) route to
    // A4PrinterName while thermal labels stay on PrinterName. Off by default for compatibility.
    public bool RouteA4Separately { get; set; } = false;
    public string A4PrinterName { get; set; } = "";

    // Extra page hosts allowed to print besides *.fbdshipping.com and this PC, for a 魔方
    // reached another way: "10.0.0.5", "erp.example.com" or "*.example.com".
    public List<string> AllowedOrigins { get; set; } = new();
}
