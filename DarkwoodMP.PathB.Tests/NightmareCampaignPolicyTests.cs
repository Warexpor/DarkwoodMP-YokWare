using DWMPHorde;
using Xunit;

namespace DarkwoodMP.PathB.Tests;

public class NightmareCampaignPolicyTests
{
    [Theory]
    [InlineData(0, true, false, false, false, false, 9, 4)]
    [InlineData(10, true, false, false, false, false, 0, 7)]
    [InlineData(20, false, false, false, false, false, 0, 5)]
    [InlineData(20, false, false, true, false, false, 0, 4)]
    [InlineData(20, false, false, true, true, false, 0, 3)]
    [InlineData(20, false, false, true, false, true, 0, 3)]
    [InlineData(20, true, false, true, true, true, 0, 1)]
    [InlineData(20, true, false, false, false, false, 9, 2)]
    [InlineData(20, true, true, true, true, true, 9, 1)]
    public void StartingLivesFollowNativePrecedence(int difficulty, bool backer, bool trueIronman,
        bool supernature, bool expanded, bool gungHo, int mutator, int expected)
    {
        Assert.Equal(expected, NightmareCampaignPolicy.StartingLives(difficulty, backer, trueIronman,
            supernature, expanded, gungHo, mutator, prefabLives: 4));
    }

    [Theory]
    [InlineData(-13500, 600, -13500)]
    [InlineData(-1, null, -1)]
    [InlineData(0, 11500, 0)]
    [InlineData(null, 3500, 3500)]
    [InlineData(int.MinValue, -3500, -3500)]
    [InlineData(null, null, 0)]
    public void SignedProgressUsesOnlyPersonalState(int? backup, int? localCheckpoint, int expected)
        => Assert.Equal(expected, NightmareCampaignPolicy.SyringeProgressForLoad(backup, localCheckpoint));

    [Fact]
    public void SkillSeedIsStableAcrossCampaignReload()
    {
        var campaign = Guid.Parse("0c203baa-92dd-428c-8d6c-2b46a70439d9");
        float seed = NightmareCampaignPolicy.SkillSeed(campaign);
        Assert.InRange(seed, float.Epsilon, 1f);
        Assert.Equal(seed, NightmareCampaignPolicy.SkillSeed(Guid.Parse(campaign.ToString("N"))));
    }

    [Theory]
    [InlineData("0", true, 0f)]
    [InlineData("20", true, 20f)]
    [InlineData("60", true, 60f)]
    [InlineData("75", true, 75f)]
    [InlineData("90", true, 90f)]
    [InlineData("-1", false, 0f)]
    [InlineData("91", false, 0f)]
    [InlineData("NaN", false, 0f)]
    [InlineData("Infinity", false, 0f)]
    [InlineData("bad", false, 0f)]
    public void ClockHoldDurationValidationRejectsInvalidValues(string payload, bool expectedOk, float expectedSeconds)
    {
        Assert.Equal(expectedOk, NightmareCampaignPolicy.TryParseClockHoldSeconds(payload, out float seconds));
        Assert.Equal(expectedSeconds, seconds);
    }

    [Fact]
    public void ClockHoldActiveRequiresFutureExpiry()
    {
        Assert.True(NightmareCampaignPolicy.IsClockHoldActive(120f, 100f));
        Assert.False(NightmareCampaignPolicy.IsClockHoldActive(100f, 100f));
        Assert.False(NightmareCampaignPolicy.IsClockHoldActive(99f, 100f));
    }

    [Theory]
    [InlineData(33, 1, 0, 5, true)]
    [InlineData(41, 2, 10, 5, true)]
    [InlineData(13, 1, 0, 5, true)]
    [InlineData(9, 3, 0, 5, true)]
    [InlineData(9, 2, 0, 5, false)]
    [InlineData(3, 1, 20, 5, true)]
    [InlineData(3, 1, 10, 5, false)]
    [InlineData(33, 0, 20, 5, false)]
    public void WeakOvenNightMatchesNativeCalendarAndHideoutRules(int day, int hideoutId, int difficulty, int month, bool expected)
        => Assert.Equal(expected, NightmareCampaignPolicy.IsWeakOvenNight(day, hideoutId, difficulty, month));

    [Theory]
    [InlineData(1, 0, 100f, false, 10)]
    [InlineData(1, 20, 100f, false, 30)]
    [InlineData(2, 10, 70f, false, 27)]
    [InlineData(1, 10, 50f, false, 12)]
    [InlineData(1, 20, 100f, true, 21)]
    public void LureDrainMatchesNativeDifficultyAndSizeRules(int amount, int difficulty, float maxHealth, bool isDog, int expected)
        => Assert.Equal(expected, NightmareCampaignPolicy.LureDrain(amount, difficulty, maxHealth, isDog));

    [Fact]
    public void AllNightmarePatchFilesGateWithPrepare()
    {
        string modRoot = TestPaths.ModDir;
        string[] files = Directory.GetFiles(modRoot, "Nightmare*.cs", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        foreach (string file in files)
        {
            string text = File.ReadAllText(file);
            if (!text.Contains("[HarmonyPatch"))
                continue;
            Assert.True(text.Contains("Prepare()"), $"Missing Prepare() gate in {Path.GetFileName(file)}");
        }
    }
}
