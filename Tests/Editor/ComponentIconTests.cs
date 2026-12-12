#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Tests.Editor
{
    using System;
    using System.Reflection;
    using NUnit.Framework;
    using UI;
    using UnityEditor;
    using UnityEngine;

    public sealed class ComponentIconTests
    {
        private const string IconRoot = "Packages/com.wallstop-studios.dxcommandterminal/Editor/Icons/";

        [TestCase(typeof(TerminalUI))]
        [TestCase(typeof(CommandPaletteUI))]
        public void TerminalComponentUsesThePackageMark(Type component)
        {
            foreach (CustomAttributeData attribute in component.GetCustomAttributesData())
            {
                if (attribute.AttributeType == typeof(IconAttribute))
                {
                    Assert.That(attribute.ConstructorArguments[0].Value, Is.EqualTo(IconRoot + "DxTerminal.png"));
                    return;
                }
            }

            Assert.Fail($"{component.Name} needs an icon.");
        }

        [TestCase("DxTerminal.png", 16)]
        [TestCase("DxTerminal@2x.png", 32)]
        [TestCase("d_DxTerminal.png", 16)]
        [TestCase("d_DxTerminal@2x.png", 32)]
        public void EditorCanLoadTheMarkAtItsNativeSize(string name, int size)
        {
            Texture2D icon = AssetDatabase.LoadAssetAtPath<Texture2D>(IconRoot + name);
            Assert.That(icon != null, Is.True, name);
            Assert.That(icon.width, Is.EqualTo(size));
            Assert.That(icon.height, Is.EqualTo(size));
            Assert.That(icon.mipmapCount, Is.EqualTo(1));
        }
    }
}
#endif
