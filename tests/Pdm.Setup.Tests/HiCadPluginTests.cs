using Pdm.Setup;

namespace Pdm.Setup.Tests;

/// <summary>E7: Eintrag des PDM-Plugins in HiCADs Plugins.config (nur der eigene Eintrag wird geaendert).</summary>
public sealed class HiCadPluginTests
{
    private const string Config = """
        <?xml version="1.0" encoding="utf-8" ?>
        <Plugins>
          <Plugin Assembly="HiCAD.Plugin.KISSsoft.dll" Enabled="yes">
            <Condition><File Assembly="ksofthicad.dll" LocationType="Registry" Key="HKEY_LOCAL_MACHINE\SOFTWARE\X" Value="" /></Condition>
          </Plugin>
          <Plugin Assembly="HiCAD.KISSsoft.dll" Enabled="no" />
        </Plugins>
        """;

    [Fact]
    public void Neuer_Eintrag_kommt_ans_Ende_und_der_Rest_bleibt_gleich()
    {
        var result = HiCadPlugin.Register(Config);
        Assert.Contains("<Plugin Assembly=\"Pdm.HiCad.dll\" Enabled=\"yes\" LocationType=\"Path\" RelativePath=\"PdmWE\" />", result);
        Assert.StartsWith(Config[..Config.LastIndexOf("</Plugins>", StringComparison.Ordinal)], result);
        Assert.Equal(result, HiCadPlugin.Register(result));                                // zweimal = einmal
    }

    [Fact]
    public void Deaktivieren_aendert_nur_den_eigenen_Eintrag()
    {
        var on = HiCadPlugin.Register(Config);
        var off = HiCadPlugin.Register(on, enabled: false);
        Assert.Contains("Assembly=\"Pdm.HiCad.dll\" Enabled=\"no\"", off);
        Assert.Contains("<Plugin Assembly=\"HiCAD.Plugin.KISSsoft.dll\" Enabled=\"yes\">", off);
        Assert.Equal(Config, HiCadPlugin.Register(Config, enabled: false));               // ohne Eintrag: nichts tun
    }

    [Fact]
    public void Ungueltige_Datei_wird_nicht_ueberschrieben()
    {
        Assert.Throws<InvalidOperationException>(() => HiCadPlugin.Register("<Plugin />"));
    }
}
