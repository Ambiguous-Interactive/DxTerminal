namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
#if ENABLE_INPUT_SYSTEM && UNITY_EDITOR
    using System.Collections;
    using UnityEngine.InputSystem;
    using UnityEngine.TestTools;

    /*
        The package CI project opts into Unity.InputSystem.TestFramework.
        Keep the separate fixture here so installing the package in a game
        does not require enabling Unity's own Input System tests.
    */
    public sealed class ShippedPadTests : InputTestFixture
    {
        [UnityTest]
        public IEnumerator ViewAndMenuToHealWithVisibleFocus()
        {
            TerminalActionsTests scenario = new();
            scenario.SetUp();
            try
            {
                yield return scenario.DrivePad(() =>
                {
                    currentTime += 1.1;
                });
            }
            finally
            {
                scenario.TearDown();
            }
        }
    }
#endif
}
