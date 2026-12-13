namespace WallstopStudios.DxCommandTerminal.Editor.Helper
{
    using System;
    using System.IO;
    using UnityEditor;
    using UnityEngine;
    using Object = UnityEngine.Object;
    using PackageInfo = UnityEditor.PackageManager.PackageInfo;

    internal static class DirectoryHelper
    {
        internal static string GetAssetFolder(Object asset)
        {
            string path = AssetDatabase.GetAssetPath(asset);
            if (string.IsNullOrWhiteSpace(path) || AssetDatabase.IsValidFolder(path))
            {
                return path ?? string.Empty;
            }

            return (Path.GetDirectoryName(path) ?? string.Empty).Replace('\\', '/');
        }

        internal static bool TryGetAssetFolder(string directory, out string folder)
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                folder = string.Empty;
                return false;
            }

            if (!Path.IsPathRooted(directory))
            {
                if (AssetDatabase.IsValidFolder(directory))
                {
                    folder = directory;
                    return true;
                }

                folder = string.Empty;
                return false;
            }

            if (Directory.Exists(directory))
            {
                string path = Normalize(directory);
                if (TryMap(path, Application.dataPath, "Assets", out folder))
                {
                    return true;
                }

                // Local UPM packages can live outside the project. Only their virtual path is searchable.
                foreach (PackageInfo package in PackageInfo.GetAllRegisteredPackages())
                {
                    if (!string.IsNullOrEmpty(package.resolvedPath) && TryMap(path, package.resolvedPath, package.assetPath, out folder))
                    {
                        return true;
                    }
                }
            }

            folder = string.Empty;
            return false;
        }

        private static string Normalize(string path)
        {
            return Path.GetFullPath(path).Replace('\\', '/').TrimEnd('/');
        }

        private static bool TryMap(string path, string root, string assetRoot, out string folder)
        {
            string prefix = Normalize(root);
            StringComparison comparison = Application.platform == RuntimePlatform.WindowsEditor ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (string.Equals(path, prefix, comparison) || path.StartsWith(prefix + "/", comparison))
            {
                string relative = assetRoot + path.Substring(prefix.Length);
                if (AssetDatabase.IsValidFolder(relative))
                {
                    folder = relative;
                    return true;
                }
            }

            folder = string.Empty;
            return false;
        }
    }
}
