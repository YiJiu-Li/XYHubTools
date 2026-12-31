using UnityEngine.UIElements;

namespace Framework.XYEditor
{
    // Small retained field builders shared only by the Rokid tools.
    internal static class RokidFields
    {
        internal static TextField Input(string title, string current, System.Action<string> changed, int height = 0)
        {
            var field = new TextField(title) { multiline = height > 0 };
            if (height > 0)
            {
                field.AddToClassList("xy-multiline");
                field.style.minHeight = height;
                field.style.whiteSpace = WhiteSpace.Normal;
            }
            field.SetValueWithoutNotify(current ?? "");
            field.AddToClassList("xy-input");
            field.RegisterValueChangedCallback(e => changed(e.newValue));
            return field;
        }

        internal static Toggle Check(string title, bool current, System.Action<bool> changed)
        {
            var field = new Toggle(title);
            field.SetValueWithoutNotify(current);
            field.AddToClassList("xy-input");
            field.RegisterValueChangedCallback(e => changed(e.newValue));
            return field;
        }

        internal static VisualElement Actions()
        {
            var row = XYUIToolkit.Row();
            row.style.flexWrap = Wrap.Wrap;
            return row;
        }
    }
}
