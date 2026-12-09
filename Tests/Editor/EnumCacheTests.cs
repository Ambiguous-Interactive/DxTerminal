namespace WallstopStudios.DxCommandTerminal.Tests.Editor
{
    using System;
    using Backend;
    using NUnit.Framework;

    /// <summary>
    ///     Behavior pins for the shared per-type <see cref="EnumCache{T}"/> and
    ///     the boxed <see cref="BoxedEnumNames"/> lookup: names and values stay
    ///     index-aligned, name parse answers exactly what the Enum.IsDefined +
    ///     Enum.TryParse pair it replaced answered, and membership covers every
    ///     declared value including non-contiguous ones and aliases (#480).
    /// </summary>
    public sealed class EnumCacheTests
    {
        [Test]
        public void NonEnumInstantiationsStayHarmless()
        {
            /*
                Unity Mono hoists the type-initializer check of a referenced
                static class past runtime guards, so TryGet<T> for any T touches
                EnumCache<T>; the initializer must answer empty tables for a
                non-enum T instead of throwing (CoreCLR initializes lazily and
                never runs it here; Mono runs it eagerly and gets empty tables).
            */
            Assert.AreEqual(0, EnumCache<bool>.Values.Length);
            Assert.AreEqual(0, EnumCache<bool>.Names.Length);
            Assert.IsFalse(EnumCache<bool>.IsDefined(default));
            Assert.IsFalse(EnumCache<bool>.TryParseName("true", out _));
        }

        [Test]
        public void NamesAndValuesStayAligned()
        {
            Assert.AreEqual(EnumCache<Gapped>.Names.Length, EnumCache<Gapped>.Values.Length, "Names and values must align by index");
            Assert.AreEqual(3, EnumCache<Gapped>.Values.Length, "Distinct declared members appear once each");
#pragma warning disable CS0618 // The pinned zero sentinel is obsolete by contract.
            Assert.AreEqual("Unknown", EnumCache<Gapped>.Names[0]);
            Assert.AreEqual(Gapped.Unknown, EnumCache<Gapped>.Values[0]);
#pragma warning restore CS0618
            Assert.AreEqual("A", EnumCache<Gapped>.Names[1]);
            Assert.AreEqual(Gapped.A, EnumCache<Gapped>.Values[1]);
            Assert.AreEqual("B", EnumCache<Gapped>.Names[2]);
            Assert.AreEqual(Gapped.B, EnumCache<Gapped>.Values[2]);
        }

        [Test]
        public void TryParseNameResolvesDeclaredNamesCaseSensitivelyByDefault()
        {
            Assert.IsTrue(EnumCache<Gapped>.TryParseName("B", out Gapped parsed, ignoreCase: false));
            Assert.AreEqual(Gapped.B, parsed);
            Assert.IsFalse(EnumCache<Gapped>.TryParseName("b", out _, ignoreCase: false), "The replaced Enum.IsDefined gate was case-sensitive");
            Assert.IsFalse(EnumCache<Gapped>.TryParseName("2", out _, ignoreCase: false), "Numeric strings are not names");
            Assert.IsFalse(EnumCache<Gapped>.TryParseName(null, out _, ignoreCase: false));
        }

        [Test]
        public void TryParseNameFoldsCaseWhenAsked()
        {
            Assert.IsTrue(EnumCache<Gapped>.TryParseName("b", out Gapped parsed, ignoreCase: true));
            Assert.AreEqual(Gapped.B, parsed);
        }

        [Test]
        public void IsDefinedAnswersNonContiguousMembersButNotGaps()
        {
            Assert.IsTrue(EnumCache<Gapped>.IsDefined(Gapped.A));
            Assert.IsTrue(EnumCache<Gapped>.IsDefined(Gapped.B));
#pragma warning disable CS0618 // The pinned zero sentinel is obsolete by contract.
            Assert.IsTrue(EnumCache<Gapped>.IsDefined(Gapped.Unknown), "The zero sentinel is a declared member");
#pragma warning restore CS0618
            Assert.IsFalse(EnumCache<Gapped>.IsDefined((Gapped)2), "The gap between Unknown and A is not a member");
        }

        [Test]
        public void AliasesParseToTheirSharedValueAndRepeatLikeGetValues()
        {
            Assert.IsTrue(EnumCache<Aliased>.TryParseName("First", out Aliased parsed, ignoreCase: false));
            Assert.AreEqual((Aliased)1, parsed);
            Assert.IsTrue(EnumCache<Aliased>.TryParseName("Second", out parsed, ignoreCase: false));
            Assert.AreEqual((Aliased)1, parsed, "Both alias names answer the shared value");
            Assert.IsTrue(EnumCache<Aliased>.IsDefined((Aliased)1), "The aliased value is declared");
            Assert.AreEqual(4, EnumCache<Aliased>.Values.Length, "GetValues repeats aliases, and the cache mirrors it");
        }

        [Test]
        public void BoxedLookupAnswersDeclaredMembers()
        {
            object boxed = (Wide)(1UL << 40);
            Assert.IsTrue(BoxedEnumNames.TryGetName(boxed, out string name));
            Assert.AreEqual("High", name);
            object negative = (Narrow)(-2);
            Assert.IsTrue(BoxedEnumNames.TryGetName(negative, out name));
            Assert.AreEqual("BelowZero", name);
        }

        [Test]
        public void BoxedLookupAnswersGapsCompositesAndAliasesWithFalse()
        {
            Assert.IsFalse(BoxedEnumNames.TryGetName((Gapped)2, out _), "The gap is not a declared member");
            Assert.IsFalse(BoxedEnumNames.TryGetName(Wide.Low | Wide.High, out _), "Composites are not declared members");
            Assert.IsFalse(BoxedEnumNames.TryGetName((Aliased)1, out _), "The runtime owns which alias name ToString reports");
            Assert.IsFalse(BoxedEnumNames.TryGetName("not an enum", out _), "Non-enum values answer false");
            Assert.IsFalse(BoxedEnumNames.TryGetName(null, out _));
        }

        private enum Wide : ulong
        {
            [Obsolete("Use a valid wide member")]
            Unknown = 0,

            Low = 1UL << 10,

            High = 1UL << 40,
        }

        private enum Narrow : sbyte
        {
            [Obsolete("Use a valid narrow member")]
            Unknown = 0,

            AboveZero = 1,

            BelowZero = -2,
        }

        private enum Gapped
        {
            [Obsolete("Use a valid gapped member")]
            Unknown = 0,

            A = 1,

            B = 5,
        }

        private enum Aliased
        {
            [Obsolete("Use a valid aliased member")]
            Unknown = 0,

            First = 1,

            Second = 1,

            Other = 2,
        }
    }
}
