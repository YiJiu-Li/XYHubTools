using System;
using System.Collections.Generic;
using Framework.XYEditor.VideoCompressor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Framework.XYEditor
{
    // Retained controls shared only by the six media and asset tools. No polling draws
    // controls: the attached view updates status values, or rebuilds on a state transition.
    internal static class MediaForm
    {
        internal static ScrollView Page()
        {
            var page = new ScrollView(ScrollViewMode.Vertical);
            page.style.flexGrow = 1;
            return page;
        }

        internal static VisualElement Card(VisualElement parent, string title)
        {
            var card = XYUIToolkit.Card(title);
            parent.Add(card);
            return card;
        }

        internal static VisualElement Row(VisualElement parent)
        {
            var row = XYUIToolkit.Row();
            row.style.flexWrap = Wrap.Wrap;
            parent.Add(row);
            return row;
        }

        internal static Label Note(VisualElement parent, string text)
        {
            var note = XYUIToolkit.Text(text);
            note.style.whiteSpace = WhiteSpace.Normal;
            parent.Add(note);
            return note;
        }

        internal static void Help(VisualElement parent, string text, HelpBoxMessageType severity = HelpBoxMessageType.Info) => parent.Add(XYUIToolkit.HelpBox(text, severity));
        internal static Button Button(VisualElement parent, string text, Action clicked, bool primary = false)
        {
            var button = primary ? XYUIToolkit.PrimaryButton(text, clicked) : XYUIToolkit.SecondaryButton(text, clicked);
            parent.Add(button);
            return button;
        }

        internal static T Field<T, V>(VisualElement parent, T field, V value, Action<V> changed)
            where T : BaseField<V>
        {
            field.SetValueWithoutNotify(value);
            field.RegisterValueChangedCallback(e => changed(e.newValue));
            field.AddToClassList("xy-input");
            parent.Add(field);
            return field;
        }

        internal static PopupField<string> Choice(VisualElement parent, string title, int index, string[] names, Action<int> changed)
        {
            var field = new PopupField<string>(title, new List<string>(names), Mathf.Clamp(index, 0, names.Length - 1));
            field.RegisterValueChangedCallback(e => changed(field.index));
            field.AddToClassList("xy-input");
            parent.Add(field);
            return field;
        }

        internal static Toggle Check(VisualElement p, string s, bool v, Action<bool> change) => Field(p, new Toggle(s), v, change);
        internal static Foldout Fold(VisualElement p, string title, bool expanded, Action<bool> change)
        {
            var f = new Foldout
            {
                text = title,
                value = expanded
            };
            f.RegisterValueChangedCallback(e =>
            {
                if (e.target == f)
                    change(e.newValue);
            });
            p.Add(f);
            return f;
        }

        internal static void Visible(VisualElement e, bool on) => e.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
        internal static ProgressBar Progress(VisualElement p)
        {
            var bar = new ProgressBar
            {
                lowValue = 0,
                highValue = 1
            };
            p.Add(bar);
            return bar;
        }

        internal static VisualElement FFmpeg(VisualElement p, Action installed)
        {
            var box = Card(p, "FFmpeg 运行时");
            var message = Note(box, "");
            var bar = Progress(box);
            var start = Button(box, "下载并校验 FFmpeg（约 95 MB）", () => FFmpegDownloader.StartDownload(installed));
            var stop = Button(box, "取消下载", FFmpegDownloader.CancelDownload);
            void Sync()
            {
                bool busy = FFmpegDownloader.IsDownloading;
                string error = FFmpegDownloader.LastError;
                message.text = !string.IsNullOrEmpty(error) ? error : busy ? FFmpegDownloader.Status : "未检测到 FFmpeg，可按需安装到跨工程共享缓存。";
                Visible(bar, busy);
                Visible(stop, busy);
                Visible(start, !busy);
                if (busy)
                {
                    bar.value = FFmpegDownloader.Progress;
                    bar.title = Mathf.RoundToInt(bar.value * 100) + "%";
                }
            }

            Sync();
            box.schedule.Execute(Sync).Every(250);
            return box;
        }

        internal static void Footer(VisualElement p)
        {
            Button(p, "作者：依旧 · GitHub", () => Application.OpenURL("https://github.com/YiJiu-Li"));
        }
    }
}
