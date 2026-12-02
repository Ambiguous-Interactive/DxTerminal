namespace WallstopStudios.DxCommandTerminal.SourceGenerators.Tests
{
    using System;
    using System.Diagnostics;
    using System.Text;
    using Microsoft.CodeAnalysis.CSharp;
    using Xunit;

    /*
        The PLAN.md T05 generator timing gate: p95 < 25 ms of generator
        execution per affected assembly at the reference workload (1,000
        commands). The fixture mixes the shapes a real assembly carries -
        public commands, private commands in partial holders, and rejected
        signatures - so the walk, emission, and companion grouping are all in
        the measured window. Compilation and fixture construction stay
        outside it; only RunGenerators is timed, warmed up first per the
        plan's steady-state sampling rules.

        CI asserts the gate statistic on shared hosted runners, whose
        scheduling noise dominates the p95 tail (issue #104: PR #103 flaked
        with p95 30.986 ms / median 4.624 ms, then passed on re-run with the
        same driver; local p95 5.991 ms / median 2.751 ms). This suite
        therefore gates the median at the plan's 25 ms ceiling and adds two
        tripwires: median < 12 ms (about 3x the hosted baseline - catches
        flat multi-x generator regressions the ceiling tolerates) and
        p95 < 60 ms (about 2x the observed hosted noise - catches gross tail
        regressions). The strict p95 < 25 ms gate remains the plan's target
        and is evidenced on the pinned local environment (PLAN.md pinned
        environments rule).

        The 12 ms baseline tripwire was calibrated against the hosted CI
        baseline when it measured ~4 ms ("about 3x the hosted baseline");
        the generator's cost grew with the typed-catalog work and the
        hosted median now sits at 7.2-12.1 ms (TRX artifacts of master
        runs 45890626223, 46595972807, 46747698136, 46810515385,
        46824895332, Nov 26 - Dec 2). A band on the observed upper edge
        fires on unchanged code - it did locally (issue #402: master and
        a generator-untouched branch both failed at host load >= 8) and
        in CI (PR #404's own lane, median 12.145 vs budget 12.000). The
        band is recalibrated to 18 ms (1.5x the observed hosted max,
        still under the 25 ms ceiling) and, because a loaded local
        container's median noise is wider still, it is enforced only
        where the calibration holds: CI sets
        DX_GENERATOR_TIMING_ENFORCE_BASELINE=1; local runs report the
        verdict instead of asserting it. The 25 ms ceiling and the
        p95 < 60 ms tail tripwire stay unconditional.

        The non-parallelized collection keeps every other test compilation
        off the CPU cores during the measured window; on two-core CI runners
        the default collection parallelism put the p95 over the gate.
     */
    [CollectionDefinition("GeneratorTimingGateSequential", DisableParallelization = true)]
    public sealed class GeneratorTimingGateSequentialDefinition { }

    [Collection("GeneratorTimingGateSequential")]
    public sealed class GeneratorTimingGateTests
    {
        private const int ReferenceCommandCount = 1000;
        private const int WarmupRuns = 20;
        private const int SampleCount = 1000;
        private const string F3 = "F3";

        private const double GateMilliseconds = 25.0;
        private const double BaselineTripwireMilliseconds = 18.0;
        private const double TripwireMilliseconds = 60.0;

        private const string BaselineTripwireVariable = "DX_GENERATOR_TIMING_ENFORCE_BASELINE";

        private readonly ITestOutputHelper _output;

        public GeneratorTimingGateTests(ITestOutputHelper output)
        {
            _output = output;
        }

        internal static bool ShouldEnforceBaselineTripwire(string configured)
        {
            return string.Equals(configured, "1", StringComparison.Ordinal);
        }

        private static double RunOnce(CSharpGeneratorDriver driver, CSharpCompilation compilation)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out _);
            stopwatch.Stop();
            return stopwatch.Elapsed.TotalMilliseconds;
        }

        private static double Percentile(double[] sortedSamples, double fraction)
        {
            int index = (int)Math.Ceiling(fraction * sortedSamples.Length) - 1;
            if (index < 0)
            {
                index = 0;
            }

            return sortedSamples[index];
        }

        /*
            One attributed method per command: every 50th is private inside a
            partial holder (companion path), every 100th has a rejected
            signature (accessor path), the rest are public (direct path).
        */
        private static string BuildReferenceFixture()
        {
            StringBuilder fixture = new StringBuilder(ReferenceCommandCount * 96);
            fixture.AppendLine("namespace Fixtures");
            fixture.AppendLine("{");
            fixture.AppendLine("    using WallstopStudios.DxCommandTerminal.Attributes;");
            fixture.AppendLine("    using WallstopStudios.DxCommandTerminal.Backend;");
            fixture.AppendLine();
            fixture.AppendLine("    public static partial class ReferenceCommands");
            fixture.AppendLine("    {");
            for (int i = 0; i < ReferenceCommandCount; ++i)
            {
                if (i % 100 == 99)
                {
                    fixture.AppendLine("        [RegisterCommand] public static void Rejected" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "(int wrong) { }");
                }
                else if (i % 50 == 49)
                {
                    fixture.AppendLine(
                        "        [RegisterCommand] private static void Private" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "(CommandArg[] args) { }"
                    );
                }
                else
                {
                    fixture.AppendLine(
                        "        [RegisterCommand] public static void Public" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "(CommandArg[] args) { }"
                    );
                }
            }

            fixture.AppendLine("    }");
            fixture.AppendLine("}");
            return fixture.ToString();
        }

        [Fact]
        public void GeneratorExecutionStaysUnderTheTimingGate()
        {
            CSharpCompilation compilation = TestCompilationFactory.CreateCompilation("GeneratorTimingGate", BuildReferenceFixture());

            CSharpGeneratorDriver driver = CSharpGeneratorDriver.Create(new WallstopStudios.DxCommandTerminal.SourceGenerators.CommandCatalogGenerator());

            for (int i = 0; i < WarmupRuns; ++i)
            {
                RunOnce(driver, compilation);
            }

            double[] samples = new double[SampleCount];
            for (int i = 0; i < SampleCount; ++i)
            {
                samples[i] = RunOnce(driver, compilation);
            }

            Array.Sort(samples);
            double median = Percentile(samples, 0.5);
            double p95 = Percentile(samples, 0.95);
            double max = samples[samples.Length - 1];
            _output.WriteLine(
                $"Generator execution over {ReferenceCommandCount} commands, "
                    + $"{SampleCount} warmed samples: "
                    + $"median {median:F3} ms, p95 {p95:F3} ms, max {max:F3} ms "
                    + $"(gate median < {GateMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)} ms, "
                    + $"tripwires median < {BaselineTripwireMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)} ms, "
                    + $"p95 < {TripwireMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)} ms)"
            );

            bool enforceBaselineTripwire = ShouldEnforceBaselineTripwire(Environment.GetEnvironmentVariable(BaselineTripwireVariable) ?? string.Empty);
            bool baselineCrossed = BaselineTripwireMilliseconds <= median;
            string baselineMode = enforceBaselineTripwire
                ? "enforced"
                : "report-only - set " + BaselineTripwireVariable + "=1 to enforce (CI calibrates this tripwire against the hosted baseline, issue #402)";
            _output.WriteLine(
                "Baseline tripwire (median < "
                    + BaselineTripwireMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + " ms): "
                    + (baselineCrossed ? "CROSSED" : "below")
                    + " at median "
                    + median.ToString(F3, System.Globalization.CultureInfo.InvariantCulture)
                    + " ms; "
                    + baselineMode
            );

            Assert.True(
                median < GateMilliseconds,
                $"Generator execution tripwire crossed: statistic=median n={SampleCount} "
                    + $"measured={median.ToString(F3, System.Globalization.CultureInfo.InvariantCulture)} ms "
                    + $"budget={GateMilliseconds.ToString(F3, System.Globalization.CultureInfo.InvariantCulture)} ms "
                    + $"margin={(GateMilliseconds - median).ToString(F3, System.Globalization.CultureInfo.InvariantCulture)} ms "
                    + $"| median={median.ToString(F3, System.Globalization.CultureInfo.InvariantCulture)} ms p95={p95.ToString(F3, System.Globalization.CultureInfo.InvariantCulture)} ms max={max.ToString(F3, System.Globalization.CultureInfo.InvariantCulture)} ms"
            );
            if (enforceBaselineTripwire)
            {
                Assert.True(
                    median < BaselineTripwireMilliseconds,
                    $"Generator execution baseline tripwire crossed: statistic=median "
                        + $"n={SampleCount} "
                        + $"measured={median.ToString(F3, System.Globalization.CultureInfo.InvariantCulture)} ms "
                        + $"budget={BaselineTripwireMilliseconds.ToString(F3, System.Globalization.CultureInfo.InvariantCulture)} ms "
                        + $"margin={(BaselineTripwireMilliseconds - median).ToString(F3, System.Globalization.CultureInfo.InvariantCulture)} ms "
                        + "- a flat multi-x regression can pass the 25 ms ceiling; "
                        + $"| median={median.ToString(F3, System.Globalization.CultureInfo.InvariantCulture)} ms p95={p95.ToString(F3, System.Globalization.CultureInfo.InvariantCulture)} ms max={max.ToString(F3, System.Globalization.CultureInfo.InvariantCulture)} ms"
                );
            }

            Assert.True(
                p95 < TripwireMilliseconds,
                $"Generator execution tail tripwire crossed: statistic=p95 n={SampleCount} "
                    + $"measured={p95.ToString(F3, System.Globalization.CultureInfo.InvariantCulture)} ms "
                    + $"budget={TripwireMilliseconds.ToString(F3, System.Globalization.CultureInfo.InvariantCulture)} ms "
                    + $"margin={(TripwireMilliseconds - p95).ToString(F3, System.Globalization.CultureInfo.InvariantCulture)} ms "
                    + $"| median={median.ToString(F3, System.Globalization.CultureInfo.InvariantCulture)} ms p95={p95.ToString(F3, System.Globalization.CultureInfo.InvariantCulture)} ms max={max.ToString(F3, System.Globalization.CultureInfo.InvariantCulture)} ms"
            );
        }

        [Theory]
        [InlineData(null, false)]
        [InlineData("", false)]
        [InlineData("0", false)]
        [InlineData("true", false)]
        [InlineData("1", true)]
        [InlineData(" 1", false)]
        public void BaselineTripwireEnforcementFollowsTheConfigurationVariable(string configured, bool expected)
        {
            Assert.Equal(expected, ShouldEnforceBaselineTripwire(configured));
        }
    }
}
