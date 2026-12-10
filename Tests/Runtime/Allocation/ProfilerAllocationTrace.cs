namespace WallstopStudios.DxCommandTerminal.Tests.Runtime.Allocation
{
#if UNITY_EDITOR
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Text;
    using NUnit.Framework;
    using Unity.Profiling;
    using UnityEditor.Profiling;
    using UnityEditorInternal;

    internal sealed class ProfilerAllocationTrace : IDisposable
    {
        private const string AllocationMarkerName = "GC.Alloc";
        private const int AttributionPathMarkers = 8;
        private const int AttributionPathLength = 240;
        private static readonly TimeSpan PublicationTimeout = TimeSpan.FromSeconds(5);

        public IReadOnlyList<(long Bytes, int Events)> Samples
        {
            get { return _samples; }
        }

        public IReadOnlyList<List<(long Bytes, string Path)>> WindowEvents
        {
            get { return _windowEvents; }
        }

        private readonly List<(long Bytes, int Events)> _samples;
        private readonly List<List<(long Bytes, string Path)>> _windowEvents;
        private readonly bool _wasEnabled;
        private readonly string _readyName;
        private readonly string _windowName;
        private readonly ProfilerMarker _ready;
        private readonly ProfilerMarker _window;

        public ProfilerAllocationTrace(int capacity)
        {
            string traceName = $"DxTerminal.AllocationTest.{Guid.NewGuid():N}";
            _readyName = traceName + ".Ready";
            _windowName = traceName + ".Window";
            _ready = new ProfilerMarker(ProfilerCategory.Scripts, _readyName);
            _window = new ProfilerMarker(ProfilerCategory.Scripts, _windowName);
            _samples = new List<(long Bytes, int Events)>(capacity);
            _windowEvents = new List<List<(long Bytes, string Path)>>(capacity);
            _wasEnabled = ProfilerDriver.enabled;
            ProfilerDriver.enabled = true;
        }

        private static string DescribeHistory()
        {
            return $"Profiler enabled: {ProfilerDriver.enabled}. Retained frames: {ProfilerDriver.firstFrameIndex} to {ProfilerDriver.lastFrameIndex}.";
        }

        /*
            RawFrameDataView flattens the window's call tree depth-first, so a
            stack of pending child counts rebuilds each allocation's ancestor
            chain. The chain is the only attribution the frame data carries;
            it names the engine subsystem behind every GC.Alloc event.
        */
        private static void CollectWindowEvents(RawFrameDataView frame, int allocationId, int windowIndex, int end, List<(long Bytes, string Path)> events)
        {
            List<int> pendingChildren = new List<int>(16);
            List<string> ancestors = new List<string>(16);
            pendingChildren.Add(frame.GetSampleChildrenCount(windowIndex));
            for (int index = windowIndex + 1; index < end && 0 < pendingChildren.Count; ++index)
            {
                int markerId = frame.GetSampleMarkerId(index);
                int children = frame.GetSampleChildrenCount(index);
                pendingChildren[pendingChildren.Count - 1] -= 1;
                if (markerId == allocationId)
                {
                    long bytes = frame.GetSampleMetadataAsLong(index, 0);
                    events.Add((bytes, DescribeAncestors(ancestors)));
                }

                /*
                    Allocation samples are leaves in practice, but a version
                    that attaches children must not end the walk early, so
                    every sample with children extends the stack.
                */
                if (0 < children)
                {
                    ancestors.Add(frame.GetMarkerName(markerId) ?? "<unknown>");
                    pendingChildren.Add(children);
                }

                /*
                    The root entry counts the window's children but carries no
                    name, so its final pop must not shrink the name stack.
                */
                while (0 < pendingChildren.Count && pendingChildren[pendingChildren.Count - 1] == 0)
                {
                    pendingChildren.RemoveAt(pendingChildren.Count - 1);
                    if (0 < ancestors.Count && ancestors.Count == pendingChildren.Count)
                    {
                        ancestors.RemoveAt(ancestors.Count - 1);
                    }
                }
            }
        }

        private static string DescribeAncestors(List<string> ancestors)
        {
            int first = Math.Max(0, ancestors.Count - AttributionPathMarkers);
            StringBuilder builder = new StringBuilder();
            for (int index = first; index < ancestors.Count; ++index)
            {
                if (0 < builder.Length)
                {
                    builder.Append(" > ");
                }

                builder.Append(ancestors[index]);
            }

            if (0 < builder.Length && 0 < first)
            {
                builder.Insert(0, "... > ");
            }

            string path = builder.ToString();
            return path.Length <= AttributionPathLength ? path : path.Substring(path.Length - AttributionPathLength);
        }

        public void Dispose()
        {
            ProfilerDriver.enabled = _wasEnabled;
        }

        public void Record(Action subject)
        {
            using (_window.Auto())
            {
                subject();
            }
        }

        public IEnumerator WaitUntilReady()
        {
            Stopwatch timeout = Stopwatch.StartNew();
            int frames = 0;
            do
            {
                _ready.Begin();
                _ready.End();
                yield return null;
                ++frames;
                ReadAvailable(_readyName);
                if (0 < _samples.Count)
                {
                    TestContext.Out.WriteLine($"Allocation profiler ready after {frames} frames ({timeout.ElapsedMilliseconds} ms)");
                    _samples.Clear();
                    _windowEvents.Clear();
                    yield break;
                }
            } while (timeout.Elapsed < PublicationTimeout);

            Assert.Fail($"The profiler did not publish a warm-up marker after {frames} frames. {DescribeHistory()}");
        }

        public IEnumerator WaitForSamples(int expected)
        {
            Stopwatch timeout = Stopwatch.StartNew();
            do
            {
                yield return null;
                ReadAvailable(_windowName);
                if (expected <= _samples.Count)
                {
                    break;
                }
            } while (timeout.Elapsed < PublicationTimeout);

            Assert.That(_samples.Count, Is.EqualTo(expected), $"The profiler must retain every marked window. {DescribeHistory()}");
        }

        private void ReadAvailable(string markerName)
        {
            _samples.Clear();
            _windowEvents.Clear();
            int firstFrame = ProfilerDriver.firstFrameIndex;
            int lastFrame = ProfilerDriver.lastFrameIndex;
            // The newest frame may still receive samples.
            for (int index = Math.Max(0, firstFrame); index < lastFrame; ++index)
            {
                using RawFrameDataView frame = ProfilerDriver.GetRawFrameDataView(index, 0);
                if (!frame.valid)
                {
                    continue;
                }

                ReadFrame(frame, markerName);
            }
        }

        private void ReadFrame(RawFrameDataView frame, string markerName)
        {
            int windowId = frame.GetMarkerId(markerName);
            if (windowId == FrameDataView.invalidMarkerId)
            {
                return;
            }

            int allocationId = frame.GetMarkerId(AllocationMarkerName);
            int sampleCount = frame.sampleCount;
            for (int index = 0; index < sampleCount; ++index)
            {
                if (frame.GetSampleMarkerId(index) != windowId)
                {
                    continue;
                }

                int end = index + 1 + frame.GetSampleChildrenCountRecursive(index);
                long bytes = 0;
                int events = 0;
                for (int child = index + 1; child < end; ++child)
                {
                    if (frame.GetSampleMarkerId(child) == allocationId)
                    {
                        bytes += frame.GetSampleMetadataAsLong(child, 0);
                        ++events;
                    }
                }

                _samples.Add((bytes, events));
                List<(long Bytes, string Path)> windowEvents = new List<(long Bytes, string Path)>(events);
                CollectWindowEvents(frame, allocationId, index, end, windowEvents);
                _windowEvents.Add(windowEvents);
                index = end - 1;
            }
        }
    }
#endif
}
