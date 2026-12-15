namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.Collections;
    using System.IO;
    using System.Threading.Tasks;
    using NUnit.Framework;
    using Persistence;
    using Themes;
    using UI;
    using UnityEngine;
    using UnityEngine.TestTools;
    using Object = UnityEngine.Object;

    public sealed class TerminalThemePersisterTests
    {
        private const int FrameBudget = 600;

        private string _path;
        private GameObject _root;

        private static IEnumerator FinishSaves(IEnumerator first, IEnumerator second)
        {
            for (int i = 0; i < FrameBudget; ++i)
            {
                bool a = first != null && first.MoveNext();
                bool b = second != null && second.MoveNext();
                if (!a && !b)
                {
                    yield break;
                }

                // Alternate the order in which two coroutines see a completed read.
                (first, second) = (b ? second : null, a ? first : null);
                yield return null;
            }
            Assert.Fail("The settings write did not finish.");
        }

        private static IEnumerator WaitForRead(FilePersister writer)
        {
            for (int i = 0; i < FrameBudget && writer.NextRead != null; ++i)
            {
                yield return null;
            }
            Assert.That(writer.NextRead, Is.Null);
            Assert.That(writer.Saving, Is.True);
        }

        [SetUp]
        public void SetUp()
        {
            _path = Path.Combine(Application.temporaryCachePath, $"DxTerminal-theme-{Guid.NewGuid():N}.json");
            _root = new GameObject(nameof(TerminalThemePersisterTests));
            // Drive each save by hand without starting a real terminal or touching the user's settings.
            _root.SetActive(false);
        }

        [TearDown]
        public void TearDown()
        {
            if (_root != null)
            {
                Object.Destroy(_root);
            }
            if (_path != null)
            {
                File.Delete(_path);
            }
        }

        [Test]
        public void MissingThemeListStartsEmptyAndRetainsTheFirstEntry()
        {
            FilePersister source = CreateTerminal("one", "dx-dark-theme");
            TerminalThemeConfigurations settings = new() { configurations = null };
            Assert.That(settings.TryGetConfiguration(source.terminal, out _), Is.False);
            TerminalThemeConfiguration value = source.GetConfiguration().Value;
            Assert.That(settings.AddOrUpdate(value), Is.True);
            Assert.That(settings.AddOrUpdate(value), Is.False);
            Assert.That(settings.TryGetConfiguration(source.terminal, out TerminalThemeConfiguration saved), Is.True);
            Assert.That(saved, Is.EqualTo(value));
        }

        [UnityTest]
        public IEnumerator EmptyThemeFileRecoversOnLoadAndSave()
        {
            FilePersister source = CreateTerminal("one", "dx-dark-theme");
            foreach (bool hydrate in new[] { true, false })
            {
                File.WriteAllText(_path, string.Empty);
                yield return FinishSaves(source.Sync(hydrate), null);
                TerminalThemeConfigurations saved = JsonUtility.FromJson<TerminalThemeConfigurations>(File.ReadAllText(_path));
                Assert.That(saved.configurations, Has.Count.EqualTo(1));
                Assert.That(saved.configurations[0], Is.EqualTo(source.GetConfiguration().Value));
            }
        }

        [UnityTest]
        public IEnumerator ConcurrentThemeSavesKeepBothTerminalIdsAndEarlierEntries()
        {
            FilePersister first = CreateTerminal("one", "dx-dark-theme");
            FilePersister second = CreateTerminal("two", "dx-paper-theme");
            TerminalThemeConfiguration original = new()
            {
                terminalId = "other",
                theme = "phosphor-theme",
                font = "existing",
            };
            TerminalThemeConfigurations settings = new();
            settings.AddOrUpdate(original);
            File.WriteAllText(_path, JsonUtility.ToJson(settings));
            yield return FinishSaves(first.Sync(true), second.Sync(true));
            AssertSavedThemes(first, second, original);

            first.terminal._persistedTheme = "phosphor-theme";
            second.terminal._persistedTheme = "dx-high-contrast-theme";
            yield return FinishSaves(second.Sync(false), first.Sync(false));
            AssertSavedThemes(first, second, original);
        }

        [UnityTest]
        public IEnumerator ThemeChangesPersistWhileTheGameIsPaused()
        {
            FilePersister source = CreateTerminal("paused", "dx-dark-theme");
            GameObject host = new("Paused theme writer");
            float previous = Time.timeScale;
            try
            {
                host.SetActive(false);
                FilePersister writer = host.AddComponent<FilePersister>();
                writer.PathForTest = _path;
                writer.terminal = source.terminal;
                writer.savePeriod = 0f;
                Time.timeScale = 0f;
                host.SetActive(true);
                yield return WaitForTheme(writer, "dx-dark-theme");
                writer.terminal._persistedTheme = "dx-paper-theme";
                yield return WaitForTheme(writer, "dx-paper-theme");
            }
            finally
            {
                Time.timeScale = previous;
                Object.Destroy(host);
            }
        }

        [UnityTest]
        public IEnumerator ReenabledTerminalKeepsTheChoiceMadeDuringStartup()
        {
            FilePersister source = CreateTerminal("changing", "dx-dark-theme");
            TerminalThemePack pack = ScriptableObject.CreateInstance<TerminalThemePack>();
            GameObject host = new("Interrupted theme reader");
            TaskCompletionSource<string> read = new();
            try
            {
                pack._themeNames.Add("dx-dark-theme");
                pack._themeNames.Add("dx-paper-theme");
                pack._themeNames.Add("phosphor-theme");
                source.terminal._themePack = pack;
                TerminalThemeConfigurations settings = new();
                settings.AddOrUpdate(source.GetConfiguration().Value);
                string saved = JsonUtility.ToJson(settings);
                File.WriteAllText(_path, saved);
                source.terminal._persistedTheme = "dx-paper-theme";
                host.SetActive(false);
                FilePersister writer = host.AddComponent<FilePersister>();
                writer.PathForTest = _path;
                writer.terminal = source.terminal;
                writer.savePeriod = 0f;
                writer.NextRead = read.Task;
                host.SetActive(true);
                yield return WaitForRead(writer);
                writer.terminal._persistedTheme = "phosphor-theme";
                host.SetActive(false);
                read.SetResult(saved);
                yield return null;
                host.SetActive(true);
                yield return WaitForTheme(writer, "phosphor-theme");
                Assert.That(writer.terminal.CurrentTheme, Is.EqualTo("phosphor-theme"));
            }
            finally
            {
                read.TrySetCanceled();
                Object.Destroy(host);
                Object.Destroy(pack);
            }
        }

        [UnityTest]
        public IEnumerator ThemeChangedDuringASaveCanBeReverted()
        {
            FilePersister source = CreateTerminal("reverted", "dx-dark-theme");
            GameObject host = new("Changing theme writer");
            TaskCompletionSource<string> read = new();
            try
            {
                host.SetActive(false);
                FilePersister writer = host.AddComponent<FilePersister>();
                writer.PathForTest = _path;
                writer.terminal = source.terminal;
                writer.savePeriod = 0f;
                host.SetActive(true);
                yield return WaitForTheme(writer, "dx-dark-theme");
                writer.NextRead = read.Task;
                writer.terminal._persistedTheme = "dx-paper-theme";
                yield return WaitForRead(writer);
                writer.savePeriodically = false;
                writer.terminal._persistedTheme = "phosphor-theme";
                read.SetResult(File.ReadAllText(_path));
                yield return WaitForTheme(writer, "phosphor-theme");
                writer.terminal._persistedTheme = "dx-paper-theme";
                writer.savePeriodically = true;
                yield return WaitForTheme(writer, "dx-paper-theme");
            }
            finally
            {
                read.TrySetCanceled();
                Object.Destroy(host);
            }
        }

        private IEnumerator WaitForTheme(FilePersister writer, string theme)
        {
            for (int i = 0; i < FrameBudget; ++i)
            {
                if (!writer.Saving && File.Exists(_path))
                {
                    TerminalThemeConfigurations settings = JsonUtility.FromJson<TerminalThemeConfigurations>(File.ReadAllText(_path));
                    if (
                        settings != null
                        && settings.TryGetConfiguration(writer.terminal, out TerminalThemeConfiguration saved)
                        && string.Equals(theme, saved.theme, StringComparison.Ordinal)
                    )
                    {
                        yield break;
                    }
                }
                yield return null;
            }
            Assert.Fail($"The paused terminal did not save {theme}.");
        }

        private FilePersister CreateTerminal(string id, string theme)
        {
            GameObject child = new(id);
            child.transform.SetParent(_root.transform);
            TerminalUI terminal = child.AddComponent<TerminalUI>();
            terminal.id = id;
            terminal._persistedTheme = theme;
            FilePersister source = child.AddComponent<FilePersister>();
            source.terminal = terminal;
            source.PathForTest = _path;
            return source;
        }

        private void AssertSavedThemes(FilePersister first, FilePersister second, TerminalThemeConfiguration original)
        {
            TerminalThemeConfigurations saved = JsonUtility.FromJson<TerminalThemeConfigurations>(File.ReadAllText(_path));
            Assert.That(saved.configurations, Has.Count.EqualTo(3));
            Assert.That(saved.configurations, Does.Contain(original));
            Assert.That(saved.configurations, Does.Contain(first.GetConfiguration().Value));
            Assert.That(saved.configurations, Does.Contain(second.GetConfiguration().Value));
        }

        private sealed class FilePersister : TerminalThemePersister
        {
            protected override string ThemeFile
            {
                get { return PathForTest; }
            }

            internal bool Saving
            {
                get { return _persisting; }
            }

            internal string PathForTest;
            internal Task<string> NextRead;

            internal override Task<string> ReadThemeFileAsync(string path)
            {
                Task<string> read = NextRead;
                NextRead = null;
                return read ?? base.ReadThemeFileAsync(path);
            }

            internal IEnumerator Sync(bool hydrate)
            {
                return CheckAndPersistAnyChanges(hydrate);
            }
        }
    }
}
