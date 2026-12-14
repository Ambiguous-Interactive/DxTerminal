namespace WallstopStudios.DxCommandTerminal.Editor.CustomEditors
{
#if UNITY_EDITOR
    using System;
    using System.Collections.Generic;
    using Extensions;
    using Helper;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;
    using Object = UnityEngine.Object;

    internal sealed class TerminalPackControls<T>
        where T : Object
    {
        private readonly SerializedObject _serialized;
        private readonly Func<List<T>> _items;

        // A failed read returns null. Keep that entry until it can be checked.
        private readonly Func<T, bool?> _accept;
        private readonly Action _afterEdit;
        private readonly Label _summary;
        private readonly Button _repair;
        private readonly Button _sort;
        private string _directory;

        internal TerminalPackControls(VisualElement parent, SerializedObject serialized, string path, Func<List<T>> items, Func<T, bool?> accept, Action afterEdit = null)
        {
            _serialized = serialized;
            _items = items;
            _accept = accept;
            _afterEdit = afterEdit;
            _summary = TerminalEditorStyles.Text(string.Empty, "dx-detail");
            parent.Add(_summary);
            parent.Add(new PropertyField(serialized.FindProperty(path)));
            _repair = new Button(() =>
            {
                Change("Remove invalid entries", entries =>
                {
                    RemoveInvalid(entries, _accept);
                });
            })
            {
                name = "Repair",
                text = "Remove invalid entries",
                tooltip = "Remove missing, duplicate or unsupported entries from this pack.",
            };
            parent.Add(_repair);
            _sort = new Button(() =>
            {
                Change("Sort pack", entries =>
                {
                    entries.SortByName();
                });
            })
            {
                name = "Sort",
                text = "Sort by name",
            };
            parent.Add(_sort);
            Refresh();
            _summary.TrackSerializedObjectValue(serialized, current =>
            {
                Refresh();
            });
        }

        internal static void RemoveInvalid(List<T> entries, Func<T, bool?> accept)
        {
            HashSet<T> visited = new();
            entries.RemoveAll(item =>
            {
                return item == null || !visited.Add(item) || accept(item) == false;
            });
        }

        internal void AddFolders(VisualElement parent, Predicate<T> filter = null)
        {
            string ownFolder = DirectoryHelper.GetAssetFolder(_serialized.targetObject);
            Button here = new(() =>
            {
                Add(ownFolder);
            })
            {
                text = "Add from this folder",
                tooltip = ownFolder,
            };
            here.SetEnabled(!string.IsNullOrEmpty(ownFolder));
            parent.Add(here);
            parent.Add(
                new Button(() =>
                {
                    string directory = EditorUtility.OpenFolderPanel("Select folder", _directory ?? Application.dataPath, string.Empty);
                    if (!string.IsNullOrEmpty(directory))
                    {
                        _directory = directory;
                        Add(directory);
                    }
                })
                {
                    text = "Choose folder…",
                    name = "AddFolder",
                }
            );

            void Add(string directory)
            {
                if (!DirectoryHelper.TryGetAssetFolder(directory, out string folder))
                {
                    _summary.text = "Choose a folder in Assets or an installed package.";
                    return;
                }

                string[] guids = AssetDatabase.FindAssets($"t:{typeof(T).Name}", new[] { folder });
                HashSet<T> known = new(_items());
                List<T> additions = new();
                foreach (string guid in guids)
                {
                    T item = AssetDatabase.LoadAssetAtPath<T>(AssetDatabase.GUIDToAssetPath(guid));
                    if (item != null && known.Add(item) && _accept(item) == true && (filter == null || filter(item)))
                    {
                        additions.Add(item);
                    }
                }
                if (additions.Count == 0)
                {
                    _summary.text = "No new matches in this folder.";
                    return;
                }

                Change("Add to pack", entries =>
                {
                    entries.AddRange(additions);
                    entries.SortByName();
                });
            }
        }

        internal void Change(string label, Action<List<T>> action)
        {
            _serialized.ApplyModifiedProperties();
            Undo.RecordObject(_serialized.targetObject, label);
            action(_items());
            _afterEdit?.Invoke();
            EditorUtility.SetDirty(_serialized.targetObject);
            _serialized.Update();
            Refresh();
        }

        private void Refresh()
        {
            List<T> entries = _items();
            HashSet<T> known = new();
            int invalid = 0;
            int unreadable = 0;
            foreach (T entry in entries)
            {
                bool? supported = entry != null && known.Add(entry) ? _accept(entry) : false;
                if (!supported.HasValue)
                {
                    ++unreadable;
                }
                else if (!supported.Value)
                {
                    ++invalid;
                }
            }
            _summary.text = invalid == 0 ? $"{entries.Count} in pack" : $"{invalid} invalid or repeated out of {entries.Count}";
            if (0 < unreadable)
            {
                _summary.text += $". Could not read {unreadable}.";
            }
            _repair.style.display = invalid == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            _sort.SetEnabled(!entries.IsSorted(UnityObjectNameComparer.Instance));
        }
    }
#endif
}
