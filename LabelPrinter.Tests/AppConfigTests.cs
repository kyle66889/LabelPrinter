using LabelPrinter;
using LabelPrinter.Printing;
using Xunit;

namespace LabelPrinter.Tests;

public class AppConfigTests
{
    [Fact]
    public void CreateDefaultFormats_returns_three_sizes_with_expected_ports()
    {
        var formats = AppConfig.CreateDefaultFormats();

        Assert.Equal(3, formats.Count);
        Assert.Equal("4x2", formats[0].Size);
        Assert.Equal(48210, formats[0].Port);
        Assert.Equal("4x3", formats[1].Size);
        Assert.Equal(48211, formats[1].Port);
        Assert.Equal("4x6", formats[2].Size);
        Assert.Equal(48212, formats[2].Port);
        Assert.True(formats[2].IsDefault);
        Assert.All(formats, f => Assert.Equal(f.Size, f.Alias));
        // First-run defaults: size rows off; MZL compat is the only enabled path.
        Assert.All(formats, f => Assert.False(f.Enabled));
    }

    [Fact]
    public void FirstRunDefaults_enable_startup_and_lodop_only()
    {
        var config = AppConfig.CreateFirstRunDefaults(new[] { "OneNote", "BIXOLON XD3-40d - BPL-Z", "Fax" });

        Assert.True(config.RunAtStartup);
        Assert.True(config.LodopCompat.Enabled);
        Assert.Equal("BIXOLON XD3-40d - BPL-Z", config.LodopCompat.PrinterName);
        Assert.All(config.LabelFormats, f => Assert.False(f.Enabled));
    }

    [Fact]
    public void FirstRunDefaults_enable_mofang_compat_with_the_same_printer_as_mzl()
    {
        var config = AppConfig.CreateFirstRunDefaults(new[] { "OneNote", "BIXOLON XD3-40d - BPL-Z" });

        Assert.True(config.CainiaoCompat.Enabled);
        Assert.Equal("BIXOLON XD3-40d - BPL-Z", config.CainiaoCompat.PrinterName);
        Assert.False(config.CainiaoCompat.RouteA4Separately);
        Assert.Equal("", config.CainiaoCompat.A4PrinterName);
    }

    [Fact]
    public void Mofang_compat_stays_off_when_a_real_Cainiao_component_is_installed()
    {
        var config = AppConfig.CreateFirstRunDefaults(new[] { "BIXOLON XD3" }, new[] { "菜鸟打印组件" });

        Assert.False(config.CainiaoCompat.Enabled);
        Assert.Contains("菜鸟打印组件", config.CainiaoAutoOffReason);
        Assert.True(config.LodopCompat.Enabled); // MZL is unaffected
    }

    [Fact]
    public void ApplyCainiaoDefault_turns_it_on_when_no_component_is_found()
    {
        var config = new AppConfig { CainiaoCompat = new CainiaoCompatConfig { Enabled = false } };

        config.ApplyCainiaoDefault(Array.Empty<string>());

        Assert.True(config.CainiaoCompat.Enabled);
        Assert.Null(config.CainiaoAutoOffReason);
    }

    [Fact]
    public void EnsureCainiaoPrinterIfEmpty_prefers_the_mzl_printer_on_upgrade()
    {
        // An upgraded appsettings.json has no CainiaoCompat section, so the name binds empty.
        var config = new AppConfig
        {
            LodopCompat = new LodopCompatConfig { Enabled = true, PrinterName = "MZL Printer" }
        };

        Assert.True(config.EnsureCainiaoPrinterIfEmpty(new[] { "BIXOLON X" }));
        Assert.Equal("MZL Printer", config.CainiaoCompat.PrinterName);
    }

    [Fact]
    public void EnsureCainiaoPrinterIfEmpty_keeps_an_existing_name_and_falls_back_to_the_pick()
    {
        var config = new AppConfig { CainiaoCompat = new CainiaoCompatConfig { PrinterName = "Keep Me" } };
        Assert.False(config.EnsureCainiaoPrinterIfEmpty(new[] { "BIXOLON X" }));
        Assert.Equal("Keep Me", config.CainiaoCompat.PrinterName);

        var blank = new AppConfig();
        Assert.True(blank.EnsureCainiaoPrinterIfEmpty(new[] { "Fax", "BIXOLON X" }));
        Assert.Equal("BIXOLON X", blank.CainiaoCompat.PrinterName);
    }

    [Fact]
    public void CainiaoCompat_defaults_to_enabled()
    {
        Assert.True(new AppConfig().CainiaoCompat.Enabled);
        Assert.True(new AppConfig().CainiaoCompat.PrintPreviews); // 一票一件 sends previews; print them
    }

    [Fact]
    public void PickDefaultLodopPrinterName_falls_back_to_first_when_no_bixolon()
    {
        Assert.Equal("OneNote", AppConfig.PickDefaultLodopPrinterName(new[] { "OneNote", "Fax" }));
        Assert.Equal("", AppConfig.PickDefaultLodopPrinterName(Array.Empty<string>()));
    }

    [Fact]
    public void EnsureLodopPrinterIfEmpty_only_fills_blank_name()
    {
        var config = new AppConfig
        {
            LodopCompat = new LodopCompatConfig { Enabled = true, PrinterName = "Keep Me" }
        };
        Assert.False(config.EnsureLodopPrinterIfEmpty(new[] { "BIXOLON X" }));
        Assert.Equal("Keep Me", config.LodopCompat.PrinterName);

        config.LodopCompat.PrinterName = "";
        Assert.True(config.EnsureLodopPrinterIfEmpty(new[] { "BIXOLON X" }));
        Assert.Equal("BIXOLON X", config.LodopCompat.PrinterName);
    }

    [Fact]
    public void MigrateLegacy_seeds_formats_and_folds_windows_printer_into_default()
    {
        var config = new AppConfig { PrinterName = "ZDesigner GK420t" };

        config.MigrateLegacy();

        Assert.Equal(3, config.LabelFormats.Count);
        var def = config.LabelFormats.Single(f => f.IsDefault);
        Assert.Equal("4x6", def.Size);
        Assert.Equal("ZDesigner GK420t", def.PrinterName);
    }

    [Fact]
    public void MigrateLegacy_folds_lpt_port_into_default_when_lpt_enabled()
    {
        var config = new AppConfig { UseLptPrinter = true, LptPort = "LPT2" };

        config.MigrateLegacy();

        var def = config.LabelFormats.Single(f => f.IsDefault);
        Assert.Equal("LPT2", def.PrinterName);
    }

    [Fact]
    public void MigrateLegacy_does_not_overwrite_existing_formats()
    {
        var config = new AppConfig
        {
            PrinterName = "Legacy",
            LabelFormats = new List<LabelFormat>
            {
                new() { Size = "4x6", PrinterName = "Existing", IsDefault = true }
            }
        };

        config.MigrateLegacy();

        Assert.Single(config.LabelFormats);
        Assert.Equal("Existing", config.LabelFormats[0].PrinterName);
    }

    [Fact]
    public void ValidateFormats_returns_no_errors_for_distinct_enabled_ports()
    {
        var config = new AppConfig { LabelFormats = AppConfig.CreateDefaultFormats() };

        var errors = config.ValidateFormats();

        Assert.Empty(errors);
    }

    [Fact]
    public void ValidateFormats_flags_duplicate_port_among_enabled_formats()
    {
        var config = new AppConfig { LabelFormats = AppConfig.CreateDefaultFormats() };
        config.LabelFormats[0].Enabled = true;
        config.LabelFormats[1].Enabled = true;
        config.LabelFormats[0].Port = config.LabelFormats[1].Port; // 4x2 and 4x3 collide

        var errors = config.ValidateFormats();

        Assert.Single(errors);
        Assert.Contains(config.LabelFormats[1].Port.ToString(), errors[0]);
    }

    [Fact]
    public void Save_keeps_the_hand_edited_allowed_origins()
    {
        var path = Path.Combine(Path.GetTempPath(), "LabelPrinterTests", Guid.NewGuid().ToString("N"), "appsettings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var config = new AppConfig { LabelFormats = AppConfig.CreateDefaultFormats() };
        config.CainiaoCompat.AllowedOrigins.Add("*.example.com");
        config.CainiaoCompat.RouteA4Separately = true;

        config.SaveTo(path);

        var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path)).RootElement
            .GetProperty("LabelPrinter").GetProperty("CainiaoCompat");
        Assert.Equal("*.example.com", saved.GetProperty("AllowedOrigins")[0].GetString());
        Assert.True(saved.GetProperty("RouteA4Separately").GetBoolean());
    }

    [Fact]
    public void ValidateFormats_requires_a_separate_A4_printer_when_A4_routing_is_on()
    {
        var config = new AppConfig { LabelFormats = AppConfig.CreateDefaultFormats() };
        config.CainiaoCompat.Enabled = true;
        config.CainiaoCompat.PrinterName = "BIXOLON XD3";
        config.CainiaoCompat.RouteA4Separately = true;

        config.CainiaoCompat.A4PrinterName = "";
        Assert.Contains(config.ValidateFormats(), e => e.Contains("A4"));

        config.CainiaoCompat.A4PrinterName = "bixolon xd3";
        Assert.Contains(config.ValidateFormats(), e => e.Contains("同一台"));

        config.CainiaoCompat.A4PrinterName = "HP LaserJet";
        Assert.Empty(config.ValidateFormats());

        config.CainiaoCompat.RouteA4Separately = false;
        config.CainiaoCompat.A4PrinterName = "";
        Assert.Empty(config.ValidateFormats());
    }

    [Fact]
    public void ValidateFormats_ignores_port_collisions_on_disabled_formats()
    {
        var config = new AppConfig { LabelFormats = AppConfig.CreateDefaultFormats() };
        config.LabelFormats[0].Enabled = false;
        config.LabelFormats[0].Port = config.LabelFormats[1].Port; // collision but 4x2 disabled

        var errors = config.ValidateFormats();

        Assert.Empty(errors);
    }
}
