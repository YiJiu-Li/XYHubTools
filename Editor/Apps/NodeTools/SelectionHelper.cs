using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace YZJ
{
    internal class SelectionHelper
    {
        [InitializeOnLoadMethod]
        private static void Start()
        {
            //在Hierarchy面板使用快捷键操作GameObject
            // EditorApplication.hierarchyWindowItemOnGUI += HierarchyWindowItemOnGui;

            //在Project面板使用快捷键操作资源文件
            // EditorApplication.projectWindowItemOnGUI += ProjectWindowItemOnGui;
        }

        private static void ProjectWindowItemOnGui(string guid, Rect selectionRect)
        {
            // Event currentEvent = Event.current;
            // if (selectionRect.Contains(currentEvent.mousePosition))
            // {
            //     // F2键 - 在资源管理器中显示
            //     if (currentEvent.type == EventType.KeyDown && currentEvent.keyCode == KeyCode.F2)
            //     {
            //         string strPath = AssetDatabase.GUIDToAssetPath(guid);
            //         if (Path.GetExtension(strPath) == string.Empty) //文件夹
            //         {
            //             Process.Start(Path.GetFullPath(strPath));
            //         }
            //         else //文件
            //         {
            //             Process.Start("explorer.exe", "/select," + Path.GetFullPath(strPath));
            //         }
            //         currentEvent.Use();
            //     }
            //     // Alt+P组合键 - 打印资源路径
            //     else if (
            //         currentEvent.type == EventType.KeyDown
            //         && currentEvent.keyCode == KeyCode.P
            //         && currentEvent.alt
            //     )
            //     {
            //         string strPath = AssetDatabase.GUIDToAssetPath(guid);
            //         Debug.Log(strPath);
            //         currentEvent.Use();
            //     }
            // }
        }

        private static void HierarchyWindowItemOnGui(int instanceID, Rect selectionRect)
        {
            Event e = Event.current;
            if (e.type == EventType.KeyDown)
            {
                // 空格键 - 切换游戏对象的激活状态
                if (e.keyCode == KeyCode.Space)
                {
                    ToggleGameObjcetActiveSelf();
                    e.Use();
                }
                // Alt+P组合键 - 显示游戏对象路径
                else if (e.keyCode == KeyCode.P && e.alt)
                {
                    foreach (GameObject go in Selection.gameObjects)
                    {
                        string path = GetGameObjectPath(go.transform);
                        Debug.Log(path);
                    }
                    e.Use();
                }
            }
        }

        internal static void ToggleGameObjcetActiveSelf()
        {
            Undo.RecordObjects(Selection.gameObjects, "Active");
            foreach (GameObject go in Selection.gameObjects)
            {
                go.SetActive(!go.activeSelf);
            }
        }

        // 获取GameObject的完整路径
        internal static string GetGameObjectPath(Transform transform)
        {
            string path = transform.name;
            Transform parent = transform.parent;

            while (parent != null)
            {
                path = parent.name + "/" + path;
                parent = parent.parent;
            }

            return path;
        }
    }
}
