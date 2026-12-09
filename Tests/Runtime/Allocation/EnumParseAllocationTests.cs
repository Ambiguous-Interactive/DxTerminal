namespace WallstopStudios.DxCommandTerminal.Tests.Runtime.Allocation
{
    using System;
    using Backend;
    using NUnit.Framework;

    /// <summary>
    ///     Allocation pins for the warmed enum parse paths: the shared
    ///     <see cref="EnumCache{T}"/> primitives and the CommandArg generic enum
    ///     branch that used to pay an Enum.IsDefined + boxed Enum.TryParse pair
    ///     per execution (#480).
    /// </summary>
    public sealed class EnumParseAllocationTests
    {
        private const int HardIndex = 2;

        [Test]
        public void EnumCacheNameParseIsAllocationFree()
        {
            EnumCache<SampleMode>.TryParseName("Normal", out SampleMode warm, ignoreCase: false);
            Assert.AreEqual(SampleMode.Normal, warm, "Sanity: the warmup parse must succeed");

            AllocationAssertions.AssertZeroAllocations("EnumCache name parse", () =>
            {
                EnumCache<SampleMode>.TryParseName("Normal", out _, ignoreCase: false);
            });
        }

        [Test]
        public void EnumCacheMembershipIsAllocationFree()
        {
            Assert.IsTrue(EnumCache<SampleMode>.IsDefined(SampleMode.Hard), "Sanity: declared values must be defined");

            AllocationAssertions.AssertZeroAllocations("EnumCache membership", () =>
            {
                EnumCache<SampleMode>.IsDefined(SampleMode.Hard);
            });
        }

        [Test]
        public void CommandArgEnumParseIsAllocationFree()
        {
            CommandArg argument = new("Hard");
            bool warmed = argument.TryGet(out SampleMode parsed, parserOverride: null, out bool isNamedConstant);
            Assert.IsTrue(warmed, "Sanity: the warmup parse must succeed");
            Assert.AreEqual(SampleMode.Hard, parsed, "Sanity: the warmup parse must answer the member");
            Assert.IsTrue(isNamedConstant, "Sanity: a member name parses as a named constant");

            AllocationAssertions.AssertZeroAllocations("CommandArg enum parse", () =>
            {
                argument.TryGet(out SampleMode _, parserOverride: null, out _);
            });
        }

        [Test]
        public void CommandArgEnumNumericFallbackIsAllocationFree()
        {
            CommandArg argument = new("2");
            bool warmed = argument.TryGet(out SampleMode parsed, parserOverride: null, out bool isNamedConstant);
            Assert.IsTrue(warmed, "Sanity: the numeric index path must resolve a declared value");
            Assert.AreEqual(SampleMode.Hard, parsed, "Sanity: index 2 is the last declared value");
            Assert.IsFalse(isNamedConstant, "Sanity: numeric input is not a named constant");

            AllocationAssertions.AssertZeroAllocations("CommandArg enum numeric fallback", () =>
            {
                argument.TryGet(out SampleMode _, parserOverride: null, out _);
            });
        }

        [Test]
        public void BoxedEnumNameLookupIsAllocationFree()
        {
            object boxed = SampleMode.Hard;
            bool warmed = BoxedEnumNames.TryGetName(boxed, out string warm);
            Assert.IsTrue(warmed, "Sanity: the warmup lookup must succeed");
            Assert.AreEqual("Hard", warm, "Sanity: the warmup lookup must answer the member name");

            AllocationAssertions.AssertZeroAllocations("boxed enum name lookup", () =>
            {
                BoxedEnumNames.TryGetName(boxed, out _);
            });
        }

        private enum SampleMode
        {
            [Obsolete("Use a valid sample mode")]
            Unknown = 0,

            Normal = 1,

            Hard = 2,
        }
    }
}
