namespace WallstopStudios.DxCommandTerminal.Backend
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Reflection;
    using System.Text;
    using Attributes;
    using Helper;
    using UnityEngine;

    /*
        Registry of live named values for milestone C4 (#244). Entries are
        registered through Terminal.Watch or discovered from [Watch]
        members; fps and frame are built in through typed int/float entries
        that never box. Sampling runs on the main thread at the UI's
        cadence (4 Hz by default) and writes each value into a per-entry
        reused buffer, so an idle HUD allocates nothing per frame: frames
        without a due sample pay one gate compare, and a sample whose value
        is unchanged rewrites no text. A changed displayed value costs one
        small text allocation at the sample cadence, not per frame; the
        general Func<object> path additionally boxes value-typed getters
        once per sample.
        Equality decides the rewrite, so a getter must return immutable
        values (or new instances); a mutated object behind a stable
        reference is not re-formatted.

        Discovery and registration are main-thread operations, mirroring
        shell command registration.
     */
    public sealed class CommandWatchRegistry
    {
        private const int InitialValueCapacity = 32;
        private const float MinimumDeltaTimeSeconds = 1e-5f;
        private const string CatalogTypeName = "WallstopStudios.DxCommandTerminal.Generated.WatchCatalog";
        private const BindingFlags WatchMemberFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        private const string BuiltInWatchSource = "DxTerminal built-in";

        /// <summary>
        ///     Raised when a pin is set or cleared through
        ///     <see cref="SetPinned"/>. The editor UI persists the pin set
        ///     here; the registry itself never touches UnityEditor APIs.
        /// </summary>
        public event Action PinsChanged;

        private static readonly Lazy<List<DiscoveredWatch>> DiscoveredWatches = new Lazy<List<DiscoveredWatch>>(ScanDiscoveredWatches);

        /// <summary>
        ///     Bumped on every structural change (registration, removal,
        ///     pin state) so views can rebuild from the version instead of
        ///     diffing rows.
        /// </summary>
        public long Version { get; private set; }

        public int Count
        {
            get { return _entries.Count; }
        }

        private readonly TerminalBuildOptions _build;
        private readonly List<WatchEntry> _entries;
        private readonly Dictionary<string, WatchEntry> _entriesByName;
        private readonly HashSet<string> _pinnedNames;
        private long _nextRegistrationId;
        private bool _discovered;

        public CommandWatchRegistry()
            : this(TerminalBuildProfile.Current) { }

        internal CommandWatchRegistry(TerminalBuildOptions build)
        {
            _build = build;
            _entries = new List<WatchEntry>();
            _entriesByName = new Dictionary<string, WatchEntry>(StringComparer.OrdinalIgnoreCase);
            _pinnedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _nextRegistrationId = 1;
            RegisterBuiltInWatches();
        }

        private static CommandTier NormalizeTier(CommandTier tier)
        {
            return tier is CommandTier.Player or CommandTier.Tester or CommandTier.Developer ? tier : CommandTier.Developer;
        }

        private static bool ValuesEqual(object previous, object current)
        {
            if (previous == null)
            {
                return current == null;
            }

            if (current == null)
            {
                return false;
            }

            return previous.Equals(current);
        }

        private static string NormalizeWatchName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("A watch needs a non-empty name.", nameof(name));
            }

            string trimmed = name.Trim();
            if (0 <= trimmed.IndexOf(' ', StringComparison.Ordinal))
            {
                throw new ArgumentException($"Watch name '{trimmed}' must not contain spaces; the watch command addresses watches by name.", nameof(name));
            }

            if (0 <= trimmed.IndexOf(';', StringComparison.Ordinal))
            {
                throw new ArgumentException($"Watch name '{trimmed}' must not contain ';'; pin persistence stores names ';'-separated.", nameof(name));
            }

            return trimmed;
        }

        private static List<DiscoveredWatch> ScanDiscoveredWatches()
        {
            List<DiscoveredWatch> discovered = new();
            HashSet<(Type, string)> boundWatches = new();
            HashSet<Type> reflectedTypes = new();
            Assembly[] loadedAssemblies = AppDomain.CurrentDomain.GetAssemblies();
            int assemblyCount = loadedAssemblies.Length;
            for (int index = 0; index < assemblyCount; ++index)
            {
                Assembly assembly = loadedAssemblies[index];
                if (assembly == null || assembly.IsDynamic)
                {
                    continue;
                }

                boundWatches.Clear();
                reflectedTypes.Clear();
                CollectCatalogWatches(assembly, discovered, boundWatches, reflectedTypes);

                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    types = e.Types;
                }
                catch (Exception)
                {
                    continue;
                }

                // Other source generators can add watches after this assembly's catalog is generated.
                foreach (Type type in types)
                {
                    if (!reflectedTypes.Contains(type))
                    {
                        TryCollectDiscoveredFromType(type, discovered, boundWatches);
                    }
                }
            }

            return discovered;
        }

        private static void CollectCatalogWatches(Assembly assembly, List<DiscoveredWatch> discovered, HashSet<(Type, string)> boundWatches, HashSet<Type> reflectedTypes)
        {
            WatchCatalogEntry[] entries;
            try
            {
                Type catalog = assembly.GetType(CatalogTypeName, false);
                MethodInfo collect = catalog?.GetMethod("Collect", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                entries = collect?.ReturnType == typeof(WatchCatalogEntry[]) ? (WatchCatalogEntry[])collect.Invoke(null, null) : null;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return;
            }

            if (entries == null)
            {
                return;
            }

            foreach (WatchCatalogEntry entry in entries)
            {
                if (entry.ReflectionTypeName != null)
                {
                    try
                    {
                        Type reflectedType = assembly.GetType(entry.ReflectionTypeName, false);
                        if (reflectedType != null && reflectedTypes.Add(reflectedType))
                        {
                            TryCollectDiscoveredFromType(reflectedType, discovered, boundWatches);
                        }
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                    }

                    continue;
                }

                boundWatches.Add((entry.DeclaringType, entry.MemberName));
                WatchAttribute attribute = new(entry.Name) { Format = entry.Format, Tier = entry.Tier };
                attribute.ApplyDefaultName(entry.MemberName);
                AddDiscovered(discovered, attribute, entry.DeclaringType, entry.MemberName, entry.Getter);
            }
        }

        private static void TryCollectDiscoveredFromType(Type type, List<DiscoveredWatch> discovered, HashSet<(Type, string)> boundWatches)
        {
            if (type == null)
            {
                return;
            }

            // Missing metadata for one partially loaded type must leave adjacent watches discoverable.
            try
            {
                CollectDiscoveredFromType(type, discovered, boundWatches);
            }
            catch (Exception)
            {
                return;
            }
        }

        private static void CollectDiscoveredFromType(Type type, List<DiscoveredWatch> discovered, HashSet<(Type, string)> boundWatches)
        {
            PropertyInfo[] properties = type.GetProperties(WatchMemberFlags);
            int propertyCount = properties.Length;
            for (int index = 0; index < propertyCount; ++index)
            {
                PropertyInfo property = properties[index];
                WatchAttribute attribute = property.GetCustomAttribute<WatchAttribute>(false);
                /*
                    GetGetMethod(true) is the portable read: GetMethod can come
                    back null on runtimes that only surface public accessors
                    through it, and a write-only property has neither.
                 */
                MethodInfo getter = property.GetGetMethod(true);
                if (attribute == null || getter == null || getter.GetParameters().Length != 0 || boundWatches.Contains((type, property.Name)))
                {
                    continue;
                }

                attribute.NormalizeName(property);
                AddDiscovered(discovered, attribute, type, property.Name, () =>
                {
                    return property.GetValue(null);
                });
            }

            FieldInfo[] fields = type.GetFields(WatchMemberFlags);
            int fieldCount = fields.Length;
            for (int index = 0; index < fieldCount; ++index)
            {
                FieldInfo field = fields[index];
                WatchAttribute attribute = field.GetCustomAttribute<WatchAttribute>(false);
                if (attribute == null || boundWatches.Contains((type, field.Name)))
                {
                    continue;
                }

                attribute.NormalizeName(field);
                AddDiscovered(discovered, attribute, type, field.Name, () =>
                {
                    return field.GetValue(null);
                });
            }

            MethodInfo[] methods = type.GetMethods(WatchMemberFlags);
            int methodCount = methods.Length;
            for (int index = 0; index < methodCount; ++index)
            {
                MethodInfo method = methods[index];
                WatchAttribute attribute = method.GetCustomAttribute<WatchAttribute>(false);
                if (
                    attribute == null
                    || method.GetParameters().Length != 0
                    || method.ReturnType == typeof(void)
                    || (!method.IsGenericMethod && boundWatches.Contains((type, method.Name)))
                )
                {
                    continue;
                }

                attribute.NormalizeName(method);
                AddDiscovered(discovered, attribute, type, method.Name, () =>
                {
                    return method.Invoke(null, null);
                });
            }
        }

        private static void AddDiscovered(List<DiscoveredWatch> discovered, WatchAttribute attribute, Type declaringType, string memberName, Func<object> getter)
        {
            string name;
            try
            {
                name = NormalizeWatchName(attribute.Name);
            }
            catch (ArgumentException e)
            {
                Debug.LogException(e);
                Debug.LogWarning(LogTextSanitizer.Sanitize($"[DxTerminal] [Watch] on {declaringType.Name}.{memberName} is skipped."));
                return;
            }

            if (IsDuplicateName(discovered, name))
            {
                Debug.LogWarning(LogTextSanitizer.Sanitize($"[DxTerminal] Duplicate [Watch] name '{name}' on {declaringType.Name}; the first registration wins."));
                return;
            }

            string source = $"{declaringType.Name}.{memberName}";
            discovered.Add(new DiscoveredWatch(name, source, attribute.Format, NormalizeTier(attribute.Tier), getter));
        }

        private static bool IsDuplicateName(List<DiscoveredWatch> discovered, string name)
        {
            int discoveredCount = discovered.Count;
            for (int index = 0; index < discoveredCount; ++index)
            {
                if (string.Equals(discovered[index].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static WatchValueRole ClassifyRole(object value)
        {
            if (value == null)
            {
                return WatchValueRole.Body;
            }

            if (value is string)
            {
                return WatchValueRole.String;
            }

            Type type = value.GetType();
            if (type.IsEnum || type == typeof(bool))
            {
                return WatchValueRole.Choice;
            }

            TypeCode code = Type.GetTypeCode(type);
            switch (code)
            {
                case TypeCode.Byte:
                case TypeCode.SByte:
                case TypeCode.Int16:
                case TypeCode.UInt16:
                case TypeCode.Int32:
                case TypeCode.UInt32:
                case TypeCode.Int64:
                case TypeCode.UInt64:
                case TypeCode.Single:
                case TypeCode.Double:
                case TypeCode.Decimal:
                {
                    return WatchValueRole.Number;
                }
                default:
                {
                    return WatchValueRole.Body;
                }
            }
        }

        /// <summary>
        ///     Registers a watch over a getter. The getter runs on the main
        ///     thread whenever the registry samples, so it must be cheap and
        ///     must not mutate game state. Names are unique and case-
        ///     insensitive; registering a taken name throws.
        /// </summary>
        public WatchHandle Watch<T>(string name, Func<T> getter, string source = null, string format = null, CommandTier tier = CommandTier.Developer)
        {
            if (getter == null)
            {
                throw new ArgumentNullException(nameof(getter));
            }

            Func<object> boxedGetter = () =>
            {
                return getter();
            };
            return Watch(name, boxedGetter, source, format, tier);
        }

        /// <summary>
        ///     Registers a watch whose getter already returns
        ///     <see cref="object"/>. See the typed overload for the shared
        ///     contract.
        /// </summary>
        public WatchHandle Watch(string name, Func<object> getter, string source = null, string format = null, CommandTier tier = CommandTier.Developer)
        {
            if (getter == null)
            {
                throw new ArgumentNullException(nameof(getter));
            }

            string normalized = NormalizeWatchName(name);
            EnsureDiscovered();
            if (_entriesByName.ContainsKey(normalized))
            {
                throw new ArgumentException($"A watch named '{normalized}' is already registered.", nameof(name));
            }

            return AddEntry(normalized, getter, null, null, source, format, tier);
        }

        public bool IsPinned(string name)
        {
            return !string.IsNullOrWhiteSpace(name) && _pinnedNames.Contains(name);
        }

        /// <summary>
        ///     Pins or unpins a registered watch. The HUD shows pinned
        ///     watches only. Returns false when no live watch has that name;
        ///     the pin set itself only changes for live watches so command
        ///     typos cannot seed stale pins.
        /// </summary>
        public bool SetPinned(string name, bool pinned)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            EnsureDiscovered();
            if (!_entriesByName.TryGetValue(name, out WatchEntry entry))
            {
                return false;
            }

            if (entry.Pinned == pinned)
            {
                return true;
            }

            entry.Pinned = pinned;
            if (pinned)
            {
                _pinnedNames.Add(entry.Name);
            }
            else
            {
                _pinnedNames.Remove(entry.Name);
            }

            Version++;
            PinsChanged?.Invoke();
            return true;
        }

        /// <summary>
        ///     Copies the pin set into <paramref name="output"/>, including
        ///     names whose watch is not currently registered, so persistence
        ///     round-trips are lossless.
        /// </summary>
        public void CollectPinnedNames(List<string> output)
        {
            if (output == null)
            {
                throw new ArgumentNullException(nameof(output));
            }

            output.Clear();
            foreach (string pinned in _pinnedNames)
            {
                output.Add(pinned);
            }
        }

        /// <summary>
        ///     Replaces the pin set from storage and applies it to live
        ///     entries. Names without a live watch stay in the set: the first
        ///     later registration with that name comes back pinned.
        /// </summary>
        public void LoadPins(IReadOnlyList<string> pinnedNames)
        {
            if (pinnedNames == null)
            {
                throw new ArgumentNullException(nameof(pinnedNames));
            }

            _pinnedNames.Clear();
            for (int index = 0; index < pinnedNames.Count; ++index)
            {
                string name = pinnedNames[index];
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                _pinnedNames.Add(name);
            }

            int entryCount = _entries.Count;
            for (int index = 0; index < entryCount; ++index)
            {
                WatchEntry entry = _entries[index];
                entry.Pinned = _pinnedNames.Contains(entry.Name);
            }

            Version++;
        }

        public bool TryGetEntry(string name, out WatchEntry entry)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                entry = null;
                return false;
            }

            EnsureDiscovered();
            return _entriesByName.TryGetValue(name, out entry);
        }

        /// <summary>
        ///     Copies the watch entries visible at <paramref name="activeTier"/>
        ///     in registration order into <paramref name="output"/>. Entries
        ///     above the active tier are hidden, matching how tier-restricted
        ///     commands disappear from player surfaces.
        /// </summary>
        public void CollectVisibleEntries(CommandTier activeTier, List<WatchEntry> output)
        {
            if (output == null)
            {
                throw new ArgumentNullException(nameof(output));
            }

            output.Clear();
            EnsureDiscovered();
            CommandTier normalized = NormalizeTier(activeTier);
            int entryCount = _entries.Count;
            for (int index = 0; index < entryCount; ++index)
            {
                WatchEntry entry = _entries[index];
                if ((int)normalized < (int)entry.Tier || !_build.Allows(entry.Tier))
                {
                    continue;
                }

                output.Add(entry);
            }
        }

        /// <summary>
        ///     Samples every watch visible at <paramref name="activeTier"/>:
        ///     runs each getter on the calling (main) thread and refreshes
        ///     the entry's cached text through its reused buffer. Getters
        ///     that throw are logged once and retried on later samples.
        /// </summary>
        public void Sample(CommandTier activeTier)
        {
            EnsureDiscovered();
            CommandTier normalized = NormalizeTier(activeTier);
            int entryCount = _entries.Count;
            for (int index = 0; index < entryCount; ++index)
            {
                WatchEntry entry = _entries[index];
                if ((int)normalized < (int)entry.Tier || !_build.Allows(entry.Tier))
                {
                    continue;
                }

                SampleEntry(entry);
            }
        }

        /// <summary>
        ///     Registers an integer watch whose sampling never boxes: the
        ///     typed entry caches the last value and writes digits straight
        ///     into the entry's reused buffer. See <see cref="Watch{T}"/>
        ///     for the shared contract.
        /// </summary>
        internal WatchHandle WatchInt(string name, Func<int> getter, string source, string format, CommandTier tier)
        {
            if (getter == null)
            {
                throw new ArgumentNullException(nameof(getter));
            }

            string normalized = NormalizeWatchName(name);
            if (_entriesByName.ContainsKey(normalized))
            {
                throw new ArgumentException($"A watch named '{normalized}' is already registered.", nameof(name));
            }

            return AddEntry(normalized, null, getter, null, source, format, tier);
        }

        /// <summary>Registers a float watch with the same allocation-free sampling contract as <see cref="WatchInt"/>.</summary>
        internal WatchHandle WatchFloat(string name, Func<float> getter, string source, string format, CommandTier tier)
        {
            if (getter == null)
            {
                throw new ArgumentNullException(nameof(getter));
            }

            string normalized = NormalizeWatchName(name);
            if (_entriesByName.ContainsKey(normalized))
            {
                throw new ArgumentException($"A watch named '{normalized}' is already registered.", nameof(name));
            }

            return AddEntry(normalized, null, null, getter, source, format, tier);
        }

        internal void RemoveRegistration(long registrationId)
        {
            int entryCount = _entries.Count;
            for (int index = 0; index < entryCount; ++index)
            {
                WatchEntry entry = _entries[index];
                if (entry.RegistrationId != registrationId)
                {
                    continue;
                }

                _entries.RemoveAt(index);
                _entriesByName.Remove(entry.Name);
                if (entry.Pinned)
                {
                    /*
                        The pin intent stays in the pin set keyed by name, so
                        a re-registration (or a later session's discovery)
                        comes back pinned; the set itself only changes
                        through SetPinned and LoadPins.
                     */
                    entry.Pinned = false;
                }

                Version++;
                return;
            }
        }

        /// <summary>
        ///     Applies the deferred [Watch] discovery once. The scan is
        ///     cached statically per domain, so later play sessions
        ///     (disabled domain reload included) do not rescan; registrations
        ///     the scan finds are applied once per registry instance.
        /// </summary>
        internal void EnsureDiscovered()
        {
            if (_discovered)
            {
                return;
            }

            _discovered = true;
            List<DiscoveredWatch> discovered = DiscoveredWatches.Value;
            int discoveredCount = discovered.Count;
            for (int index = 0; index < discoveredCount; ++index)
            {
                DiscoveredWatch candidate = discovered[index];
                if (_entriesByName.ContainsKey(candidate.Name))
                {
                    Debug.LogWarning(
                        LogTextSanitizer.Sanitize($"[DxTerminal] Watch '{candidate.Name}' from {candidate.Source} is already registered; keeping the existing watch.")
                    );
                    continue;
                }

                AddEntry(candidate.Name, candidate.Getter, null, null, candidate.Source, candidate.Format, candidate.Tier);
            }
        }

        private void RegisterBuiltInWatches()
        {
            /*
                Built-ins sample through typed entries: their getters run 4
                times a second for the whole session, so the general
                Func<object> path's per-sample box is not acceptable for
                them. The handles are dropped on purpose: built-in watches
                live as long as the registry does, and a dropped handle can
                never remove them.
             */
            WatchFloat(
                "fps",
                () =>
                {
                    return 1f / Mathf.Max(Time.unscaledDeltaTime, MinimumDeltaTimeSeconds);
                },
                BuiltInWatchSource,
                "F1",
                CommandTier.Player
            );
            WatchInt(
                "frame",
                () =>
                {
                    return Time.frameCount;
                },
                BuiltInWatchSource,
                null,
                CommandTier.Player
            );
        }

        private WatchHandle AddEntry(string name, Func<object> getter, Func<int> intGetter, Func<float> floatGetter, string source, string format, CommandTier tier)
        {
            string normalized = NormalizeWatchName(name);
            WatchValueKind kind =
                intGetter != null ? WatchValueKind.Int32
                : floatGetter != null ? WatchValueKind.Single
                : WatchValueKind.Object;
            WatchEntry entry = new WatchEntry(
                _nextRegistrationId,
                normalized,
                kind,
                getter,
                intGetter,
                floatGetter,
                string.IsNullOrWhiteSpace(source) ? "Script" : source,
                format,
                NormalizeTier(tier)
            );
            _nextRegistrationId++;
            _entries.Add(entry);
            _entriesByName.Add(normalized, entry);
            if (_pinnedNames.Contains(normalized))
            {
                entry.Pinned = true;
            }

            Version++;
            return new WatchHandle(this, entry.RegistrationId);
        }

        private void SampleEntry(WatchEntry entry)
        {
            switch (entry.Kind)
            {
                case WatchValueKind.Int32:
                {
                    int value = entry.IntGetter();
                    entry.LoggedSampleFailure = false;
                    if (entry.HasValue && value == entry.LastInt)
                    {
                        return;
                    }

                    entry.LastInt = value;
                    CommitSample(entry, value);
                    return;
                }
                case WatchValueKind.Single:
                {
                    float value = entry.FloatGetter();
                    entry.LoggedSampleFailure = false;
                    if (entry.HasValue && value.Equals(entry.LastFloat))
                    {
                        return;
                    }

                    entry.LastFloat = value;
                    CommitSample(entry, value);
                    return;
                }
                default:
                {
                    SampleObjectEntry(entry);
                    return;
                }
            }
        }

        private void SampleObjectEntry(WatchEntry entry)
        {
            object value;
            try
            {
                value = entry.Getter();
            }
            catch (Exception e)
            {
                if (entry.LoggedSampleFailure)
                {
                    return;
                }

                entry.LoggedSampleFailure = true;
                Debug.LogException(e);
                Debug.LogWarning(LogTextSanitizer.Sanitize($"[DxTerminal] Watch '{entry.Name}' getter threw; sampling skips it until it stops throwing."));
                return;
            }

            /*
                The getter succeeded, so the once-flag's subject is cleared;
                the guard below re-arms it when equality or formatting throws.
             */
            entry.LoggedSampleFailure = false;

            try
            {
                /*
                    ValuesEqual and the formatting run under the same guard:
                    a getter whose Equals or ToString throws must not break
                    the frame's sampling pass, and the entry keeps its last
                    committed state either way.
                 */
                if (entry.HasValue && ValuesEqual(entry.LastValue, value))
                {
                    return;
                }

                string text = FormatEntryValue(entry, value);
                entry.LastValue = value;
                entry.Role = ClassifyRole(value);
                entry.ValueText = text;
                entry.HasValue = true;
            }
            catch (Exception e)
            {
                if (entry.LoggedSampleFailure)
                {
                    return;
                }

                entry.LoggedSampleFailure = true;
                Debug.LogException(e);
                Debug.LogWarning(LogTextSanitizer.Sanitize($"[DxTerminal] Watch '{entry.Name}' value handling threw; sampling keeps the last text."));
            }
        }

        /*
            The typed paths for the numeric built-ins: the caller already
            cached the raw value (so an unchanged sample returned above), and
            the typed parameters keep the changed-value commit box-free while
            Append writes digits into the reused buffer. A changed value still
            pays one ToString for the new text, which is the documented
            per-sample cost when a displayed value actually moves - except for
            enum members, whose names come from the cached boxed table.
         */
        private void CommitSample(WatchEntry entry, int value)
        {
            StringBuilder builder = entry.Builder;
            builder.Clear();
            if (string.IsNullOrEmpty(entry.Format))
            {
                builder.Append(value);
            }
            else
            {
                builder.Append(value.ToString(entry.Format, CultureInfo.InvariantCulture));
            }

            entry.LoggedSampleFailure = false;
            entry.Role = WatchValueRole.Number;
            entry.ValueText = builder.ToString();
            entry.HasValue = true;
        }

        private void CommitSample(WatchEntry entry, float value)
        {
            StringBuilder builder = entry.Builder;
            builder.Clear();
            if (string.IsNullOrEmpty(entry.Format))
            {
                builder.Append(value);
            }
            else
            {
                builder.Append(value.ToString(entry.Format, CultureInfo.InvariantCulture));
            }

            entry.LoggedSampleFailure = false;
            entry.Role = WatchValueRole.Number;
            entry.ValueText = builder.ToString();
            entry.HasValue = true;
        }

        private string FormatEntryValue(WatchEntry entry, object value)
        {
            StringBuilder builder = entry.Builder;
            builder.Clear();
            if (value == null)
            {
                builder.Append("null");
            }
            else if (!string.IsNullOrEmpty(entry.Format))
            {
                if (value is IFormattable formattable)
                {
                    builder.Append(formattable.ToString(entry.Format, CultureInfo.InvariantCulture));
                }
                else
                {
                    builder.Append(value);
                }
            }
            else if (value is Enum && BoxedEnumNames.TryGetName(value, out string enumName))
            {
                /*
                    The cached boxed table answers the declared member's name
                    without the per-sample boxed ToString an enum Append pays;
                    undeclared values, composites, and aliases fall through to
                    that ToString, which keeps the runtime's own text for them.
                */
                builder.Append(enumName);
            }
            else
            {
                builder.Append(value);
            }

            return builder.ToString();
        }

        private sealed class DiscoveredWatch
        {
            internal readonly string Name;
            internal readonly string Source;
            internal readonly string Format;
            internal readonly CommandTier Tier;
            internal readonly Func<object> Getter;

            internal DiscoveredWatch(string name, string source, string format, CommandTier tier, Func<object> getter)
            {
                Name = name;
                Source = source;
                Format = format;
                Tier = tier;
                Getter = getter;
            }
        }

        /// <summary>One registered watch: identity, display metadata, and the last sampled value.</summary>
        public sealed class WatchEntry
        {
            public string Name { get; }

            public string Source { get; }

            public string Format { get; }

            public CommandTier Tier { get; }

            public bool Pinned { get; internal set; }

            public bool HasValue { get; internal set; }

            public string ValueText { get; internal set; }

            public WatchValueRole Role { get; internal set; }

            internal readonly long RegistrationId;
            internal readonly WatchValueKind Kind;
            internal readonly Func<object> Getter;
            internal readonly Func<int> IntGetter;
            internal readonly Func<float> FloatGetter;
            internal readonly StringBuilder Builder;
            internal object LastValue;
            internal int LastInt;
            internal float LastFloat;
            internal bool LoggedSampleFailure;

            internal WatchEntry(
                long registrationId,
                string name,
                WatchValueKind kind,
                Func<object> getter,
                Func<int> intGetter,
                Func<float> floatGetter,
                string source,
                string format,
                CommandTier tier
            )
            {
                RegistrationId = registrationId;
                Name = name;
                Kind = kind;
                Getter = getter;
                IntGetter = intGetter;
                FloatGetter = floatGetter;
                Source = source;
                Format = format;
                Tier = tier;
                Builder = new StringBuilder(InitialValueCapacity);
                Role = WatchValueRole.Body;
            }
        }

        /// <summary>How a watch's getter is stored: typed numeric paths skip the per-sample box.</summary>
        [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
        internal enum WatchValueKind
        {
            [Obsolete("Use a valid WatchValueKind value.")]
            Unknown = 0,

            /// <summary>The general Func&lt;object&gt; path; value types box once per sample.</summary>
            Object = 1,

            /// <summary>A cached Func&lt;int&gt; path with no boxing.</summary>
            Int32 = 2,

            /// <summary>A cached Func&lt;float&gt; path with no boxing.</summary>
            Single = 3,
        }

        /// <summary>The syntax role a watch value renders with, per the DESIGN.md § 3.2 roles.</summary>
        [WallstopStudios.DxCommandTerminal.Attributes.EnumHelpers]
        public enum WatchValueRole
        {
            [Obsolete("Use a valid WatchValueRole value.")]
            Unknown = 0,

            /// <summary>Numeric values; renders with syn-number.</summary>
            Number = 1,

            /// <summary>Free text; renders with syn-string.</summary>
            String = 2,

            /// <summary>Enums and bools; renders with syn-choice.</summary>
            Choice = 3,

            /// <summary>Everything else; renders as body text.</summary>
            Body = 4,
        }
    }
}
