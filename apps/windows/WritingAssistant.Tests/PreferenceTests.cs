using Microsoft.VisualStudio.TestTools.UnitTesting;
using TypeOn.Preferences;
using WritingAssistant.Engine;

namespace WritingAssistant.Tests;

[TestClass]
public sealed class PreferenceTests
{
    private static readonly PreferenceAccount First = PreferenceAccount.Create("https://sync.example.test", "first");
    private static readonly PreferenceAccount Second = PreferenceAccount.Create("https://sync.example.test", "second");
    private static readonly string DeviceA = Guid.NewGuid().ToString("N");
    private static readonly string DeviceB = Guid.NewGuid().ToString("N");
    private static readonly string Word = PreferenceState.DictionaryKey("Writng")!;

    [TestMethod]
    public void InvalidProfileIndexIsRejectedWithoutOverwritingAccountData()
    {
        using var sandbox = new ProfileDirectory();
        Directory.CreateDirectory(sandbox.Path);
        string path = Path.Combine(sandbox.Path, "profiles.json");
        foreach (var index in new object[]
        {
            new { },
            new { device = "broken", accounts = new object[0] },
            new { device = DeviceA, accounts = new object?[] { null } },
            new { device = DeviceA, accounts = new[] { new { id = "missing-endpoint" } } },
            new { device = DeviceA, accounts = new[] { new PreferenceAccount("http://sync.example.test/", "first") } },
            new { device = DeviceA, accounts = new[] { First }, active = Second }
        })
        {
            string original = System.Text.Json.JsonSerializer.Serialize(index);
            File.WriteAllText(path, original);
            Assert.ThrowsExactly<InvalidDataException>(() => new PreferenceProfiles(sandbox.Path));
            Assert.AreEqual(original, File.ReadAllText(path));
        }
    }

    [TestMethod]
    public void InvalidConnectionShowsTheFieldToFixAndNeverReturnsAnAccount()
    {
        string validKey = new('x', 43);
        foreach (var (address, id, key, field) in new[]
        {
            ("", "", "", ConnectionField.Address),
            (First.Endpoint, "Upper Case", validKey, ConnectionField.AccountId),
            ("http://sync.example.test", "first", validKey, ConnectionField.Address),
            ("https://sync.example.test/path", "first", validKey, ConnectionField.Address),
            (First.Endpoint, "first", "", ConnectionField.AccessKey),
            (First.Endpoint, "first", validKey + " ", ConnectionField.AccessKey),
        })
        {
            var error = PreferenceConnection.Validate(address, id, key, out var account);
            Assert.IsNull(account);
            Assert.IsNotNull(error);
            Assert.AreEqual(field, error.Field);
            Assert.DoesNotContain(validKey, error.Message);
        }
    }

    [TestMethod]
    public void ConnectionTrimsAddressAndIdAndDoesNotRetainTheKey()
    {
        string key = new('x', 43);
        var error = PreferenceConnection.Validate(" " + First.Endpoint + " ", " first ", key, out var account);
        Assert.IsNull(error);
        Assert.IsNotNull(account);
        Assert.AreEqual(First, account);
        Assert.DoesNotContain(key, account.ToString());
    }

    [TestMethod]
    public void WindowsProfilesPersistSeparatelyAndLateAccountRepliesAreIgnored()
    {
        using var sandbox = new ProfileDirectory();
        var profile = new PreferenceProfiles(sandbox.Path);
        profile.Set(Word, "Writng");
        profile.Switch(First);
        Assert.IsEmpty(profile.State.Read().Options.PersonalWords);
        profile.Set([("dialect", "en-GB"), ("grammar", "off"), (Word, "WRITNG")]);

        profile = new PreferenceProfiles(sandbox.Path);
        Assert.AreEqual(First, profile.Active);
        Assert.AreEqual("en-GB", profile.State.Read().Locale);
        Assert.IsFalse(profile.State.Read().Options.Grammar);
        CollectionAssert.AreEqual(new[] { "WRITNG" }, profile.State.Read().Options.PersonalWords);

        profile.Switch(Second);
        Assert.IsFalse(profile.Merge(First, PreferenceState.Empty().Set(DeviceA, Word, "Writng")));
        Assert.AreEqual("en-US", profile.State.Read().Locale);
        Assert.IsEmpty(profile.State.Read().Options.PersonalWords);
        profile.Set("punctuation", "off");

        profile.Switch(First);
        profile.Set(Word, null);
        Assert.IsEmpty(new PreferenceProfiles(sandbox.Path).State.Read().Options.PersonalWords);
        profile.Switch(null);
        CollectionAssert.AreEqual(new[] { "Writng" }, profile.State.Read().Options.PersonalWords);
        Assert.IsFalse(new PreferenceProfiles(sandbox.Path).State.Read().Options.PersonalWords.Contains("WRITNG"));
    }

    [TestMethod]
    public void OfflineMergesConvergeAndOldReplicasCannotResurrectWords()
    {
        var original = PreferenceState.Empty().Set(DeviceA, Word, "Writng");
        var offlineA = original.Set(DeviceA, Word, null).Set(DeviceA, "dialect", "en-GB");
        var offlineB = original.Set(DeviceB, Word, "WRITNG").Set(DeviceB, "dialect", "en-CA").Set(DeviceB, "spelling", "off");
        var remote = offlineA.Merge(offlineB);
        var backwards = offlineB.Merge(offlineA);
        foreach (var state in new[] { remote, backwards, remote.Merge(offlineB).Merge(original) })
        {
            Assert.AreEqual("en-CA", state.Read().Locale);
            Assert.IsFalse(state.Read().Options.Spelling);
            Assert.IsEmpty(state.Read().Options.PersonalWords);
        }
        Assert.HasCount(2, remote.Entries[Word]);
        var restored = remote.Set(DeviceB, Word, "Writng");
        var afterRetry = offlineA.Merge(restored).Merge(remote);
        CollectionAssert.AreEqual(new[] { "Writng" }, afterRetry.Read().Options.PersonalWords);
        Assert.HasCount(1, afterRetry.Entries[Word]);
    }

    [TestMethod]
    public void OptionsCrossTheRealNativeInterface()
    {
        using var checker = new CheckerClient();
        var request = new AnalysisRequest(1, "editor", "draft", 17, "en-GB",
            "😀 We was in teh color shop ,waiting.", 24, new(true, false, false, ["TEH"]));
        var result = checker.Analyze(request);
        Assert.AreEqual(24UL, result.PreferencesVersion);
        Assert.HasCount(1, result.Suggestions);
        Assert.AreEqual("color", result.Suggestions[0].Original);
        Assert.AreEqual("colour", result.Suggestions[0].Replacements[0]);
        Assert.AreEqual(request.Text.IndexOf("color", StringComparison.Ordinal), result.Suggestions[0].Start);

        var afterRemoval = checker.Analyze(request with { Preferences = new(true, false, false, []), PreferencesVersion = 25 });
        CollectionAssert.AreEqual(new[] { "teh", "color" }, afterRemoval.Suggestions.Select(item => item.Original).ToArray());
        var disabled = checker.Analyze(request with { Preferences = new(false, true, true, []), PreferencesVersion = 26 });
        CollectionAssert.AreEqual(new[] { "grammar", "punctuation" }, disabled.Suggestions.Select(item => item.Category).ToArray());
    }

    [TestMethod]
    public void AccountOriginAndDictionaryInputRejectInvalidValues()
    {
        Assert.ThrowsExactly<ArgumentException>(() => PreferenceAccount.Create("http://sync.example.test", "first"));
        Assert.ThrowsExactly<ArgumentException>(() => PreferenceAccount.Create("https://sync.example.test/path", "first"));
        Assert.ThrowsExactly<ArgumentException>(() => PreferenceAccount.Create("https://sync.example.test", "../first"));
        Assert.IsNull(PreferenceState.DictionaryKey("two words"));
        Assert.AreEqual(PreferenceState.DictionaryKey("d'artagnan"), PreferenceState.DictionaryKey("D’Artagnan"));
    }

    [TestMethod]
    public void ToneAndImpactSettingsPersistAndSyncIndependently()
    {
        using var sandbox = new ProfileDirectory();
        var profile = new PreferenceProfiles(sandbox.Path);
        Assert.IsTrue(profile.State.Read().Options.Tone);
        Assert.IsFalse(profile.State.Read().Options.Impact);
        profile.Switch(First);
        profile.Set("tone", "off");
        var otherDevice = PreferenceState.Empty().Set(DeviceB, "impact", "on");
        Assert.IsTrue(profile.Merge(First, otherDevice));

        profile = new PreferenceProfiles(sandbox.Path);
        Assert.IsFalse(profile.State.Read().Options.Tone);
        Assert.IsTrue(profile.State.Read().Options.Impact);
        profile.Switch(Second);
        Assert.IsTrue(profile.State.Read().Options.Tone);
        Assert.IsFalse(profile.State.Read().Options.Impact);
    }

    [TestMethod]
    public void NativeDeliveryEditAndLabelsRespectTheToneOffSwitch()
    {
        using var checker = new CheckerClient();
        const string text = "Mira, send the revised quote by Friday at 3 p.m. Do not miss this deadline. The client is waiting for the final estimate, and the finance team needs these figures for its review.";
        var options = PreferenceState.Empty().Read().Options;
        var request = new AnalysisRequest(1, "editor", "draft", 17, "en-US", text, 24, options, "auto");
        var on = checker.Analyze(request);
        CollectionAssert.AreEqual(new[] { "Direct", "Urgent" }, on.Tones!.Select(item => item.Label).ToArray());
        var rewrite = on.Suggestions.Single(item => item.Category == "delivery");
        Assert.AreEqual("Mira, please send the revised quote by Friday at 3 p.m.", rewrite.Replacements.Single());
        Assert.AreEqual(rewrite.Original, text[rewrite.Start..rewrite.End]);
        var off = checker.Analyze(request with { Preferences = options with { Tone = false }, PreferencesVersion = 25 });
        Assert.AreEqual(25UL, off.PreferencesVersion);
        Assert.IsNull(off.Tones);
        Assert.IsFalse(off.Suggestions.Any(item => item.Category == "delivery"));
    }

    [TestMethod]
    public void LanguageOverrideDefaultsToAutoAndPersistsPerAccount()
    {
        using var sandbox = new ProfileDirectory();
        var profile = new PreferenceProfiles(sandbox.Path);
        Assert.AreEqual("auto", profile.State.Read().LanguageMode);
        profile.Switch(First);
        profile.Set("language", "fr");

        profile = new PreferenceProfiles(sandbox.Path);
        Assert.AreEqual(First, profile.Active);
        Assert.AreEqual("fr", profile.State.Read().LanguageMode);
        profile.Switch(Second);
        Assert.AreEqual("auto", profile.State.Read().LanguageMode);
        Assert.IsTrue(profile.Merge(Second, PreferenceState.Empty().Set(DeviceB, "language", "ja")));
        Assert.AreEqual("ja", profile.State.Read().LanguageMode);
        profile.Switch(First);
        Assert.AreEqual("fr", profile.State.Read().LanguageMode);
        Assert.ThrowsExactly<ArgumentException>(() => profile.Set("language", "zh-Hant"));
    }

    private sealed class ProfileDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "TypeOn-test-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
    }
}
