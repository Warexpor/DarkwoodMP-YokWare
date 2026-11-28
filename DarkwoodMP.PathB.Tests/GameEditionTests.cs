using DWMPHorde;
using DWMPHorde.Config;
using DWMPHorde.Networking;
using Xunit;

namespace DarkwoodMP.PathB.Tests;

public class GameEditionTests
{
    [Fact]
    public void OnlyTheMatchingNightmarePairEnablesThePlaytest()
    {
        const string code = GameEditionPolicy.NightmareAssemblySha256;
        const string data = GameEditionPolicy.NightmareResourcesSha256;
        Assert.Equal(GameEdition.ReoccurringNightmare11g, GameEditionPolicy.Identify(code, data, true));
        Assert.Equal(GameEdition.Unknown, GameEditionPolicy.Identify(code, "other", true));
        Assert.Equal(GameEdition.Unknown, GameEditionPolicy.Identify("other", data, false));
        Assert.Equal(GameEdition.Unknown, GameEditionPolicy.Identify("other", "other", true));
        Assert.Equal(GameEdition.Unknown, GameEditionPolicy.Identify(code, null, true));
        Assert.Equal(GameEdition.Vanilla, GameEditionPolicy.Identify("other", "other", false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NightmareCoopRequiresBothVerifiedEditionAndOptIn(bool optedIn)
    {
        Assert.Equal(optedIn, GameEditionPolicy.EnablesNightmareCoop(GameEdition.ReoccurringNightmare11g, optedIn));
        Assert.False(GameEditionPolicy.EnablesNightmareCoop(GameEdition.Vanilla, optedIn));
        Assert.False(GameEditionPolicy.EnablesNightmareCoop(GameEdition.Unknown, optedIn));
    }

    [Fact]
    public void NightmareSetupPersistsBothChoicesAndKeepsOtherSettings()
    {
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string path = Path.Combine(dir, "yokware.cfg");
            File.WriteAllText(path, "[Network]\nConnectPort = 7789\n");
            var setup = new ModConfigStore(path, "YokWare", "", "");
            setup.Bind("Network", "ConnectPort", 7788);
            var setting = setup.Bind("Compatibility", "EnableNightmarePlaytest", false);
            Assert.False(setting.Value);

            foreach (bool enable in new[] { true, false })
            {
                setting.Value = enable;
                var nextLaunch = new ModConfigStore(path, "YokWare", "", "");
                Assert.Equal(enable, nextLaunch.Bind("Compatibility", "EnableNightmarePlaytest", false).Value);
                Assert.Equal(7789, nextLaunch.Bind("Network", "ConnectPort", 7788).Value);
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void FailedNightmareSetupKeepsThePreviousChoiceVisible()
    {
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string path = Directory.CreateDirectory(Path.Combine(dir, "yokware.cfg")).FullName;
            var setup = new ModConfigStore(path, "YokWare", "", "");
            var setting = setup.Bind("Compatibility", "EnableNightmarePlaytest", false);
            Exception error = Record.Exception(() => setting.Value = true);
            Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
            Assert.False(setting.Value);
            Assert.Empty(Directory.EnumerateFiles(dir));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void HandshakeReadsTheEditionAndRecognizesItsAbsence()
    {
        var writer = new NetWriter();
        new HandshakeMessage
        {
            ProtocolVersion = PluginInfo.ProtocolVersion,
            Edition = GameEdition.ReoccurringNightmare11g,
        }.Serialize(writer);

        byte[] data = writer.CopyData();
        var reader = new NetReader(data);
        Assert.Equal(GameEdition.ReoccurringNightmare11g, HandshakeMessage.Deserialize(reader).Edition);
        Assert.Equal(0, reader.AvailableBytes);
        Assert.Equal(GameEdition.Unknown, HandshakeMessage.Deserialize(new NetReader(data[..^1])).Edition);
    }

    [Fact]
    public void WorldPackageKeepsNightmareModesAndCampaignPreferences()
    {
        var expected = new NightmareProfileOptions
        {
            Present = true,
            Flags = 0b101101,
            Int1 = -4,
            Int2 = 3,
            Int3 = 1,
            Int4 = 14,
            Float1 = 1.25f,
            Float2 = -0.5f,
            Float3 = 2f,
            Float4 = 7.5f,
            PreferencePresence = 0b1_0011_0000_1101,
            Preferences = Enumerable.Range(-3, NightmareProfileOptions.PreferenceCount).ToArray(),
        };
        var writer = new NetWriter();
        new WorldSaveBeginMessage { NightmareOptions = expected }.Serialize(writer);
        var reader = new NetReader(writer.CopyData());
        var actual = WorldSaveBeginMessage.Deserialize(reader).NightmareOptions;
        Assert.True(actual.Present);
        Assert.Equal(expected.Flags, actual.Flags);
        Assert.Equal((expected.Int1, expected.Int2, expected.Int3, expected.Int4),
            (actual.Int1, actual.Int2, actual.Int3, actual.Int4));
        Assert.Equal((expected.Float1, expected.Float2, expected.Float3, expected.Float4),
            (actual.Float1, actual.Float2, actual.Float3, actual.Float4));
        Assert.Equal(expected.Preferences, actual.Preferences);
        Assert.Equal(expected.PreferencePresence, actual.PreferencePresence);
        Assert.Equal(0, reader.AvailableBytes);
    }
}
