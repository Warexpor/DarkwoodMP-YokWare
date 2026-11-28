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
            Version = NightmareProfileOptions.CurrentVersion,
            Flags = 0b101101,
            Supernature = 1,
            Mutator = 14,
            SkillSeed = 451f,
            PreferencePresence = (1 << 0) | (1 << 2) | (1 << 13) | (1 << 14),
            Preferences = new int[NightmareProfileOptions.PreferenceCount],
        };
        expected.Preferences[2] = 2;
        expected.Preferences[13] = 1;
        var writer = new NetWriter();
        new WorldSaveBeginMessage { NightmareOptions = expected }.Serialize(writer);
        var reader = new NetReader(writer.CopyData());
        var actual = WorldSaveBeginMessage.Deserialize(reader).NightmareOptions;
        Assert.True(actual.IsValid);
        Assert.Equal(expected.Flags, actual.Flags);
        Assert.Equal((expected.Supernature, expected.Mutator, expected.SkillSeed),
            (actual.Supernature, actual.Mutator, actual.SkillSeed));
        Assert.Equal(expected.Preferences, actual.Preferences);
        Assert.Equal(expected.PreferencePresence, actual.PreferencePresence);
        Assert.Equal(0, reader.AvailableBytes);
    }

    [Theory]
    [InlineData(2, 3, .5f)]
    [InlineData(1, 15, .5f)]
    [InlineData(1, 3, float.NaN)]
    public void InvalidNightmareCampaignIsRejected(byte version, int mutator, float seed)
    {
        var state = new NightmareProfileOptions
        {
            Version = version,
            Mutator = mutator,
            SkillSeed = seed,
            Preferences = new int[NightmareProfileOptions.PreferenceCount]
        };
        Assert.False(state.IsValid);
    }

    [Fact]
    public void SessionSettingsKeepCampaignIdentityForAReconnect()
    {
        var writer = new NetWriter();
        new SessionSettingsMessage
        {
            NightmareOptions = new NightmareProfileOptions
            {
                Version = 1,
                Mutator = 3,
                SkillSeed = .625f,
                Preferences = new int[NightmareProfileOptions.PreferenceCount]
            },
            NightmareCampaignId = "campaign-a",
            NightmareChapter = 2
        }.Serialize(writer);

        var reader = new NetReader(writer.CopyData());
        var actual = SessionSettingsMessage.Deserialize(reader);
        Assert.True(actual.NightmareOptions.IsValid);
        Assert.Equal(.625f, actual.NightmareOptions.SkillSeed);
        Assert.Equal("campaign-a", actual.NightmareCampaignId);
        Assert.Equal(2, actual.NightmareChapter);
        Assert.Equal(0, reader.AvailableBytes);
    }
}
