#if UNITY_EDITOR
namespace DxTerminalDevTools
{
    using System;
    using System.IO;
    using System.Reflection;
    using System.Threading.Tasks;
    using Newtonsoft.Json;
    using Newtonsoft.Json.Linq;
    using UnityEditor;
    using UnityEngine;

    /*
        Only the two named Pipeline test commands are available to the disposable project.
        No evaluation, arbitrary methods, or network server are needed in the Editor.
    */
    internal static class PipelineTrial
    {
        private const string Commands = "Unity.Pipeline.Editor.Commands.TestCommands, Unity.Pipeline.Editor";
        private const string State = "DxTerminal.TestBridge.Trial";
        private const string Folder = "Library/trial/";
        private const string Input = Folder + "request.json";
        private const string Output = Folder + "reply.json";

        public static void Main()
        {
            SessionState.SetBool(State, true);
            EditorApplication.delayCall += Ready;
        }

        [InitializeOnLoadMethod]
        private static void Resume()
        {
            if (SessionState.GetBool(State, false))
            {
                EditorApplication.update += Check;
            }
        }

        private static void Ready()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                EditorApplication.delayCall += Ready;
                return;
            }

            EditorApplication.update += Check;
            File.WriteAllText(Folder + "ready", Application.unityVersion);
        }

        private static void Check()
        {
            try
            {
                if (File.Exists(Folder + "done") && !EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    SessionState.EraseBool(State);
                    EditorApplication.Exit(0);
                    return;
                }
                if (!File.Exists(Input))
                {
                    return;
                }

                JObject request = JObject.Parse(File.ReadAllText(Input));
                File.Delete(Input);
                Type commands = Type.GetType(Commands, true);
                object result;
                string tool = (string)request["name"];
                if (string.Equals(tool, "run_tests", StringComparison.Ordinal))
                {
                    string filter = (string)request["arguments"]["filter"];
                    if (
                        !string.Equals(filter, "FullRingKeepsSelectedEntry", StringComparison.Ordinal)
                        && !string.Equals(filter, "MissingSerializedDocumentRecoversFromComponent", StringComparison.Ordinal)
                    )
                    {
                        throw new InvalidOperationException(filter);
                    }

                    Task start = (Task)commands.GetMethod("RunTests").Invoke(null, new object[] { "playmode", filter, "testName", false, true, 60 });
                    if (!start.IsCompleted)
                    {
                        throw new InvalidOperationException("No asynchronous test receipt");
                    }
                    result = start.GetType().GetProperty("Result").GetValue(start);
                }
                else if (string.Equals(tool, "test_status", StringComparison.Ordinal))
                {
                    result = commands.GetMethod("GetTestStatus").Invoke(null, null);
                }
                else
                {
                    throw new InvalidOperationException(tool);
                }

                string json = JsonConvert.SerializeObject(new { id = request["id"], result });
                File.WriteAllText(Output + ".tmp", json);
                File.Move(Output + ".tmp", Output);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                EditorApplication.Exit(2);
            }
        }
    }
}
#endif
