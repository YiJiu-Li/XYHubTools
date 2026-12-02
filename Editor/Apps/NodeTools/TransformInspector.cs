using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YZJ
{
    /// <summary>
    /// Transform检查器的复制数据缓存
    /// </summary>
    public class TransformInspectorCopyData
    {
        // 本地位置复制缓存
        public static Vector3 localPositionCopy = Vector3.zero;

        // 本地旋转复制缓存
        public static Quaternion localRotationCopy = Quaternion.identity;

        // 本地缩放复制缓存
        public static Vector3 loacalScaleCopy = Vector3.one;

        // 世界位置复制缓存
        public static Vector3 positionCopy = Vector3.zero;

        // 世界旋转复制缓存
        public static Quaternion rotationCopy = Quaternion.identity;
    }

    /// <summary>
    /// 自定义Transform检查器，提供额外的功能
    /// </summary>
    [CanEditMultipleObjects]
    [CustomEditor(typeof(Transform), true)]
    internal class TransformInspector : CustomCustomEditor
    {
        private float scale = 1;
        private SerializedProperty spLocalPosition;
        private SerializedProperty spLocalRotation;
        private SerializedProperty spLocalScale;
        private TransformRotationGUI rotationGUI;
        private static GUIStyle style;

        // 坐标轴锁定状态
        // private static bool lockX = false;
        // private static bool lockY = false;
        // private static bool lockZ = false;

        /// <summary>
        /// 构造函数
        /// </summary>
        internal TransformInspector()
            : base("TransformInspector") { }

        /// <summary>
        /// 场景GUI绘制
        /// </summary>
        protected override void OnSceneGUI() { }

        /// <summary>
        /// 当组件被启用时调用
        /// </summary>
        protected void OnEnable()
        {
            // 获取Transform组件的序列化属性
            spLocalPosition = serializedObject.FindProperty("m_LocalPosition");
            spLocalRotation = serializedObject.FindProperty("m_LocalRotation");
            spLocalScale = serializedObject.FindProperty("m_LocalScale");

            // 初始化缩放值
            scale = spLocalScale.FindPropertyRelative("x").floatValue;

            // 初始化UI内容
            if (s_Contents == null)
            {
                s_Contents = new Contents();
            }

            // 初始化旋转GUI
            if (rotationGUI == null)
            {
                rotationGUI = new TransformRotationGUI();
            }

            // 启用旋转GUI
            rotationGUI.OnEnable(spLocalRotation, s_Contents.rotationContent);
        }

        /// <summary>
        /// 对Vector3值进行四舍五入处理
        /// </summary>
        /// <param name="v3Value">要处理的Vector3值</param>
        /// <param name="nDecimalPoint">保留的小数位数</param>
        /// <returns>处理后的Vector3值</returns>
        private static Vector3 Round(Vector3 v3Value, int nDecimalPoint = 0)
        {
            // 计算缩放比例
            int nScale = 1;
            for (int i = 0; i < nDecimalPoint; i++)
            {
                nScale *= 10;
            }

            // 放大、四舍五入并缩小回原比例
            v3Value *= nScale;
            v3Value.x = Mathf.RoundToInt(v3Value.x);
            v3Value.y = Mathf.RoundToInt(v3Value.y);
            v3Value.z = Mathf.RoundToInt(v3Value.z);
            return v3Value / nScale;
        }

        public override void OnInspectorGUI()
        {
            if (s_Contents == null)
            {
                s_Contents = new Contents();
            }

            serializedObject.Update();

            if (style == null)
            {
                style = new GUIStyle("button");
                style.fixedWidth = 18;
                style.stretchWidth = true;
                style.fixedHeight = 16;
                style.margin = new RectOffset(0, 0, 1, 2);
            }

            EditorGUIUtility.labelWidth = 24f;
            if (!EditorGUIUtility.wideMode)
            {
                EditorGUIUtility.wideMode = true;
            }

            EditorGUILayout.PropertyField(spLocalPosition, s_Contents.positionContent);
            rotationGUI.RotationField();
            EditorGUILayout.PropertyField(spLocalScale, s_Contents.scaleContent);

            Rect rect = GUILayoutUtility.GetLastRect();
            rect.width = style.fixedWidth;
            rect.y -= 36;
            if (GUI.Button(rect, s_Contents.positionContent, style))
            {
                spLocalPosition.vector3Value = Vector3.zero;
            }

            rect.y += 18;
            if (GUI.Button(rect, s_Contents.rotationContent, style))
            {
                Undo.RecordObjects(targets, "rotationContent");
                MethodInfo method = typeof(Transform).GetMethod(
                    "SetLocalEulerAngles",
                    BindingFlags.Instance | BindingFlags.NonPublic
                );
                object[] clear = { Vector3.zero, 0 };
                for (int i = 0; i < targets.Length; i++)
                {
                    method.Invoke(targets[i], clear);
                }

                Event.current.type = EventType.Used;
            }

            rect.y += 18;
            if (GUI.Button(rect, s_Contents.scaleContent, style))
            {
                scale = 1;
                spLocalScale.vector3Value = Vector3.one;
            }

            EditorGUILayout.BeginHorizontal();
            {
                EditorGUIUtility.labelWidth = 37f;
                float newScale = EditorGUILayout.FloatField("Scale", scale);
                if (!Mathf.Approximately(scale, newScale))
                {
                    scale = newScale;
                    spLocalScale.vector3Value = Vector3.one * scale;
                }

                EditorGUILayout.LabelField("Round", GUILayout.Width(42f));
                if (GUILayout.Button(".", "MiniButtonLeft"))
                {
                    Undo.RecordObjects(targets, "Round");
                    for (int i = 0; i < targets.Length; i++)
                    {
                        Transform o = targets[i] as Transform;
                        o.localPosition = Round(o.localPosition);
                        o.localScale = Round(o.localScale);
                    }
                }

                if (GUILayout.Button(".0", "MiniButtonMid"))
                {
                    Undo.RecordObjects(targets, "Round");
                    for (int i = 0; i < targets.Length; i++)
                    {
                        Transform o = targets[i] as Transform;
                        o.localPosition = Round(o.localPosition, 1);
                        o.localScale = Round(o.localScale, 1);
                    }
                }

                if (GUILayout.Button(".00", "MiniButtonRight"))
                {
                    Undo.RecordObjects(targets, "Round");
                    for (int i = 0; i < targets.Length; i++)
                    {
                        Transform o = targets[i] as Transform;
                        o.localPosition = Round(o.localPosition, 2);
                        o.localScale = Round(o.localScale, 2);
                    }
                }
            }
            EditorGUILayout.EndHorizontal();

            // Copy
            EditorGUILayout.BeginHorizontal();
            {
                var c = GUI.color;
                GUI.color = new Color(1f, 1f, 0.5f, 1f);
                using (new EditorGUI.DisabledScope(Selection.objects.Length != 1))
                {
                    if (GUILayout.Button("Copy", "ButtonLeft"))
                    {
                        TransformInspectorCopyData.localPositionCopy = spLocalPosition.vector3Value;
                        TransformInspectorCopyData.localRotationCopy =
                            spLocalRotation.quaternionValue;
                        TransformInspectorCopyData.loacalScaleCopy = spLocalScale.vector3Value;
                        Transform t = target as Transform;
                        TransformInspectorCopyData.positionCopy = t.position;
                        TransformInspectorCopyData.rotationCopy = t.rotation;
                    }
                }

                bool isGlobal = UnityEditor.Tools.pivotRotation == PivotRotation.Global;
                GUI.color = new Color(1f, 0.5f, 0.5f, 1f);
                if (GUILayout.Button("Paste", "ButtonMid"))
                {
                    Undo.RecordObjects(targets, "Paste Local");
                    if (isGlobal)
                    {
                        PastePosition();
                        PasteRotation();
                    }
                    else
                    {
                        spLocalPosition.vector3Value = TransformInspectorCopyData.localPositionCopy;
                        spLocalRotation.quaternionValue =
                            TransformInspectorCopyData.localRotationCopy;
                        spLocalScale.vector3Value = TransformInspectorCopyData.loacalScaleCopy;
                    }
                }

                if (GUILayout.Button("PPos", "ButtonMid"))
                {
                    Undo.RecordObjects(targets, "PPos");
                    if (isGlobal)
                    {
                        PastePosition();
                    }
                    else
                    {
                        spLocalPosition.vector3Value = TransformInspectorCopyData.localPositionCopy;
                    }
                }

                if (GUILayout.Button("PRot", "ButtonMid"))
                {
                    Undo.RecordObjects(targets, "PRot");
                    if (isGlobal)
                    {
                        PasteRotation();
                    }
                    else
                    {
                        spLocalRotation.quaternionValue =
                            TransformInspectorCopyData.localRotationCopy;
                    }
                }

                using (new EditorGUI.DisabledScope(isGlobal))
                {
                    if (GUILayout.Button("PSca", "ButtonMid"))
                    {
                        Undo.RecordObjects(targets, "PSca");
                        spLocalScale.vector3Value = TransformInspectorCopyData.loacalScaleCopy;
                    }
                }

                //GUI.color = new Color(1f, 0.75f, 0.5f, 1f);
                GUIContent pivotRotationContent = s_Contents.pivotPasteGlobal;
                pivotRotationContent.text = "Global";
                if (UnityEditor.Tools.pivotRotation == PivotRotation.Local)
                {
                    pivotRotationContent = s_Contents.pivotPasteLocal;
                    pivotRotationContent.text = "Local";
                }

                GUI.color = c;
                if (GUILayout.Button(pivotRotationContent, "ButtonRight", GUILayout.MaxHeight(18)))
                {
                    UnityEditor.Tools.pivotRotation =
                        UnityEditor.Tools.pivotRotation == PivotRotation.Local
                            ? PivotRotation.Global
                            : PivotRotation.Local;
                }
            }
            EditorGUILayout.EndHorizontal();

            DrawBottomPanel(target, targets);

            Transform transform = target as Transform;
            Vector3 position = transform.position;
            if (
                Mathf.Abs(position.x) > 100000f
                || Mathf.Abs(position.y) > 100000f
                || Mathf.Abs(position.z) > 100000f
            )
            {
                EditorGUILayout.HelpBox(Contents.floatingPointWarning, MessageType.Warning);
            }

            serializedObject.ApplyModifiedProperties();
            PlayTransformKeeper.Draw(targets);
        }

        /// <summary>
        /// 粘贴旋转值到所有选中的对象
        /// </summary>
        private void PasteRotation()
        {
            foreach (Object o in targets)
            {
                var t = (Transform)o;
                t.rotation = TransformInspectorCopyData.rotationCopy;
                if (PrefabUtility.IsPartOfPrefabInstance(t)) PrefabUtility.RecordPrefabInstancePropertyModifications(t);
            }
        }

        /// <summary>
        /// 粘贴位置值到所有选中的对象
        /// </summary>
        private void PastePosition()
        {
            foreach (Object o in targets)
            {
                var t = (Transform)o;
                t.position = TransformInspectorCopyData.positionCopy;
                if (PrefabUtility.IsPartOfPrefabInstance(t)) PrefabUtility.RecordPrefabInstancePropertyModifications(t);
            }
        }

        private static BottomPanelContents s_BottomPanelContents;

        /// <summary>
        /// 底部面板UI元素内容
        /// </summary>
        private class BottomPanelContents
        {
            //public readonly GUIContent calc = new GUIContent("Calc", "运行系统计算器");

            // 自动引用按钮
            public readonly GUIContent findRef = new GUIContent(
                "自动引用",
                "通过属性名称自动查找引用"
            );

            // 编辑器调用按钮
            public readonly GUIContent calledByEditor = new GUIContent(
                "编辑器调用",
                "使用反射查找并调用\"CalledByEditor()\"函数"
            );

            // 复制编辑器调用代码按钮
            public readonly GUIContent calledByEditorc = new GUIContent(
                "复制",
                "复制\"CalledByEditor()\"代码模板"
            );

            //public readonly GUIContent button = new GUIContent("B", "复制\"[Button(\"Test\")]\"代码");
        }

        /// <summary>
        /// 绘制底部面板，提供额外功能
        /// </summary>
        /// <param name="target">当前目标对象</param>
        /// <param name="targets">选中的所有目标对象</param>
        internal static void DrawBottomPanel(Object target, IEnumerable<Object> targets)
        {
            // 处理鼠标事件
            Event e = Event.current;
            if (e != null)
            {
                if (e.type == EventType.MouseDown)
                {
                    if (e.button == 2) // 鼠标中键
                    {
                        if (e.alt) // Alt+中键：查找引用
                        {
                            Debug.Log("自动查找引用中...");
                            AutoReferencer.FindReferences(targets);
                            e.Use();
                            return;
                        }

                        // 中键：切换游戏对象激活状态
                        Debug.Log("切换对象激活状态");
                        SelectionHelper.ToggleGameObjcetActiveSelf();
                        e.Use();
                    }
                }
            }

            // 初始化底部面板内容
            if (s_BottomPanelContents == null)
            {
                s_BottomPanelContents = new BottomPanelContents();
            }

            // 绘制底部按钮
            EditorGUILayout.BeginHorizontal();
            {
                // 自动引用按钮
                if (GUILayout.Button(s_BottomPanelContents.findRef))
                {
                    Debug.Log("开始查找引用...");
                    AutoReferencer.FindReferences(targets);
                }

                // 调用编辑器方法按钮
                if (GUILayout.Button(s_BottomPanelContents.calledByEditor, "ButtonLeft"))
                {
                    Debug.Log("调用编辑器方法...");
                    AutoReferencer.CalledByEditor(targets);
                }

                // 复制编辑器方法代码模板按钮
                if (GUILayout.Button(s_BottomPanelContents.calledByEditorc, "ButtonRight"))
                {
                    Debug.Log("已复制编辑器方法模板代码到剪贴板");
                    TextEditor te = new TextEditor();
                    te.text =
                        @"
#if UNITY_EDITOR
    /// <summary>
    /// 编辑器调用方法
    /// </summary>
    private void CalledByEditor()
    {
        // 在此处添加代码
    }
#endif
";
                    te.OnFocus();
                    te.Copy();
                }
            }
            EditorGUILayout.EndHorizontal();
        }

        private static Contents s_Contents;

        /// <summary>
        /// UI内容和提示文本
        /// </summary>
        private class Contents
        {
            // 位置控制UI
            public readonly GUIContent positionContent = new GUIContent(
                "P",
                "此游戏对象相对于父对象的本地位置。点击按钮将位置重置为0。"
            );

            // 缩放控制UI
            public readonly GUIContent scaleContent = new GUIContent(
                "S",
                "此游戏对象相对于父对象的本地缩放。点击按钮将缩放重置为1。"
            );

            // 旋转控制UI
            public readonly GUIContent rotationContent = new GUIContent(
                "R",
                "此游戏对象相对于父对象的本地旋转。点击按钮将旋转重置为0。"
            );

            // 浮点精度警告提示
            public const string floatingPointWarning =
                "警告：对象位置过远！由于浮点精度限制，建议将游戏对象的世界坐标控制在较小的范围内。";

            // 本地模式UI图标
            public readonly GUIContent pivotPasteLocal = EditorGUIUtility.IconContent(
                "ToolHandleLocal",
                "本地模式|工具句柄在本地坐标系粘贴模式下。"
            );

            // 全局模式UI图标
            public readonly GUIContent pivotPasteGlobal = EditorGUIUtility.IconContent(
                "ToolHandleGlobal",
                "全局模式|工具句柄在全局坐标系粘贴模式下。"
            );
        }

        /// <summary>
        /// Transform旋转GUI包装类
        /// 通过反射调用Unity内置的旋转GUI控件
        /// </summary>
        private class TransformRotationGUI
        {
            // 旋转GUI实例
            private object transformRotationGUI;

            // OnEnable方法
            private MethodInfo onEnable;

            // 旋转字段绘制方法
            private MethodInfo rotationField;

            /// <summary>
            /// 构造函数，通过反射获取Unity内部类
            /// </summary>
            public TransformRotationGUI()
            {
                if (transformRotationGUI == null)
                {
                    // 获取Unity内部类型
                    Type type = Type.GetType("UnityEditor.TransformRotationGUI,UnityEditor");
                    // 获取相关方法
                    onEnable = type.GetMethod("OnEnable");
                    rotationField = type.GetMethod("RotationField", new Type[] { });
                    // 创建实例
                    transformRotationGUI = Activator.CreateInstance(type);
                }
            }

            /// <summary>
            /// 启用旋转GUI
            /// </summary>
            /// <param name="property">旋转属性</param>
            /// <param name="content">GUI内容</param>
            public void OnEnable(SerializedProperty property, GUIContent content)
            {
                onEnable.Invoke(transformRotationGUI, new object[] { property, content });
            }

            /// <summary>
            /// 绘制旋转控制UI
            /// </summary>
            public void RotationField()
            {
                rotationField.Invoke(transformRotationGUI, null);
            }
        }
    }
}
