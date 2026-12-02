namespace WallstopStudios.DxCommandTerminal.Extensions
{
#if UNITY_EDITOR
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Reflection;
    using System.Reflection.Emit;
    using UnityEditor;
    using UnityEngine;

    internal static class FieldAccessorFactory
    {
        internal static Func<object, object> CreateFieldGetter(FieldInfo field)
        {
#if UNITY_WEBGL
            return field.GetValue;
#else
            DynamicMethod dynamicMethod = new($"Get{field.Name}", typeof(object), new[] { typeof(object) }, field.DeclaringType, true);

            ILGenerator il = dynamicMethod.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(field.DeclaringType.IsValueType ? OpCodes.Unbox : OpCodes.Castclass, field.DeclaringType);
            il.Emit(OpCodes.Ldfld, field);
            if (field.FieldType.IsValueType)
            {
                il.Emit(OpCodes.Box, field.FieldType);
            }

            il.Emit(OpCodes.Ret);
            return (Func<object, object>)dynamicMethod.CreateDelegate(typeof(Func<object, object>));
#endif
        }
    }

    internal static class SerializedPropertyExtensions
    {
        private static readonly Dictionary<Type, Dictionary<string, Func<object, object>>> FieldProducersByType = new();
        private static readonly PropertyInfo GradientProperty = typeof(SerializedProperty).GetProperty(
            "gradientValue",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        );

        public static object GetValue(this SerializedProperty property)
        {
            switch (property.propertyType)
            {
                case SerializedPropertyType.Integer:
                    return property.intValue;
                case SerializedPropertyType.Boolean:
                    return property.boolValue;
                case SerializedPropertyType.Float:
                    return property.floatValue;
                case SerializedPropertyType.String:
                    return property.stringValue;
                case SerializedPropertyType.Color:
                    return property.colorValue;
                case SerializedPropertyType.ObjectReference:
                    return property.objectReferenceValue;
                case SerializedPropertyType.LayerMask:
                    return (LayerMask)property.intValue;
                case SerializedPropertyType.Enum:
                    return property.enumValueIndex;
                case SerializedPropertyType.Vector2:
                    return property.vector2Value;
                case SerializedPropertyType.Vector3:
                    return property.vector3Value;
                case SerializedPropertyType.Vector4:
                    return property.vector4Value;
                case SerializedPropertyType.Rect:
                    return property.rectValue;
                case SerializedPropertyType.Character:
                    return (char)property.intValue;
                case SerializedPropertyType.AnimationCurve:
                    return property.animationCurveValue;
                case SerializedPropertyType.Bounds:
                    return property.boundsValue;
                case SerializedPropertyType.Gradient:
                    return GetGradientValue(property);
                case SerializedPropertyType.Quaternion:
                    return property.quaternionValue;
                case SerializedPropertyType.Vector2Int:
                    return property.vector2IntValue;
                case SerializedPropertyType.Vector3Int:
                    return property.vector3IntValue;
                case SerializedPropertyType.RectInt:
                    return property.rectIntValue;
                case SerializedPropertyType.BoundsInt:
                    return property.boundsIntValue;
                case SerializedPropertyType.ManagedReference:
                    return property.managedReferenceValue;
                case SerializedPropertyType.Generic:
                {
                    object obj = property.serializedObject.targetObject;
                    string[] propertyNames = property.propertyPath.Split('.');

                    foreach (string name in propertyNames)
                    {
                        if (obj == null)
                        {
                            return null;
                        }

                        Type type = obj.GetType();
                        if (!FieldProducersByType.TryGetValue(type, out Dictionary<string, Func<object, object>> fieldProducersByName))
                        {
                            fieldProducersByName = new Dictionary<string, Func<object, object>>(StringComparer.Ordinal);
                            FieldProducersByType[type] = fieldProducersByName;
                        }

                        if (!fieldProducersByName.TryGetValue(name, out Func<object, object> fieldProducer))
                        {
                            FieldInfo field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                            if (field == null)
                            {
                                fieldProducer = _ =>
                                {
                                    return null;
                                };
                            }
                            else
                            {
                                fieldProducer = FieldAccessorFactory.CreateFieldGetter(field);
                            }
                            fieldProducersByName[name] = fieldProducer;
                        }

                        obj = fieldProducer(obj);
                    }

                    return obj;
                }
                default:
                    return null;
            }
        }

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

        // Special handling for Gradients, since Unity doesn't expose gradientValue in SerializedProperty
        private static Gradient GetGradientValue(SerializedProperty property)
        {
            return GradientProperty?.GetValue(property) as Gradient;
        }
    }
#endif
}
