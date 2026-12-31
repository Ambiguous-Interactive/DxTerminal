namespace WallstopStudios.DxCommandTerminal.Extensions
{
#if UNITY_EDITOR
    using System;
    using System.Collections;
    using System.Reflection;
    using UnityEditor;

    internal static class SerializedPropertyExtensions
    {
        /// <summary>
        /// Gets the instance object that contains the given SerializedProperty.
        /// </summary>
        /// <param name="property">The SerializedProperty.</param>
        /// <param name="fieldInfo">Outputs the FieldInfo of the referenced field.</param>
        /// <returns>The instance object that owns the field.</returns>
        internal static object GetEnclosingObject(this SerializedProperty property, out FieldInfo fieldInfo)
        {
            object obj = property.serializedObject.targetObject;
            if (obj == null)
            {
                fieldInfo = null;
                return null;
            }
            Type type = obj.GetType();
            string[] pathParts = property.propertyPath.Split('.');
            FieldInfo enclosingField = null;

            // Traverse the path but stop at the second-to-last field
            int partCount = pathParts.Length;
            for (int i = 0; i < partCount - 1; ++i)
            {
                string fieldName = pathParts[i];

                if (string.Equals(fieldName, "Array", StringComparison.Ordinal))
                {
                    // Move to "data[i]"
                    ++i;
                    if (partCount <= i)
                    {
                        break;
                    }

                    int index = int.Parse(pathParts[i].Replace("data[", "").Replace("]", ""));
                    obj = GetElementAtIndex(obj, index);
                    type = obj?.GetType();
                    continue;
                }

                enclosingField = type?.GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                if (enclosingField == null)
                {
                    fieldInfo = null;
                    return null;
                }

                // Move deeper but stop before the last property in the path
                if (i < partCount - 2)
                {
                    obj = enclosingField.GetValue(obj);
                    type = enclosingField.FieldType;
                }
            }

            fieldInfo = enclosingField;
            return obj;
        }

        private static object GetElementAtIndex(object obj, int index)
        {
            if (index < 0)
            {
                return null;
            }

            switch (obj)
            {
                case IList list when index < list.Count:
                    return list[index];
                case IEnumerable enumerable:
                {
                    int count = 0;
                    IEnumerator enumerator = enumerable.GetEnumerator();
                    try
                    {
                        while (enumerator.MoveNext())
                        {
                            if (index == count++)
                            {
                                return enumerator.Current;
                            }
                        }
                    }
                    finally
                    {
                        if (enumerator is IDisposable disposable)
                        {
                            disposable.Dispose();
                        }
                    }

                    break;
                }
            }

            return null;
        }
    }
#endif
}
