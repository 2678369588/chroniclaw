using UnityEngine;

namespace Chroniclaw
{
    /// <summary>
    /// GUI 文案统一入口：所有可见文本都过这里，按当前语言即时翻译。
    /// 签名与 GUILayout/GUI 原方法一致，书页代码只需把 GUILayout.Label/Button 换成 L.Label/Button。
    /// </summary>
    internal static class L
    {
        // ---------- GUILayout.Label ----------
        internal static void Label(string text, params GUILayoutOption[] options)
        { GUILayout.Label(I18n.T(text), options); }

        internal static void Label(string text, GUIStyle style, params GUILayoutOption[] options)
        { GUILayout.Label(I18n.T(text), style, options); }

        internal static void Label(GUIContent content, GUIStyle style, params GUILayoutOption[] options)
        {
            if (content != null && !string.IsNullOrEmpty(content.text))
                GUILayout.Label(new GUIContent(I18n.T(content.text), content.image, content.tooltip), style, options);
            else GUILayout.Label(content, style, options);
        }

        internal static void Label(GUIContent content, params GUILayoutOption[] options)
        {
            if (content != null && !string.IsNullOrEmpty(content.text))
                GUILayout.Label(new GUIContent(I18n.T(content.text), content.image, content.tooltip), options);
            else GUILayout.Label(content, options);
        }

        // ---------- GUILayout.Button ----------
        internal static bool Button(string text, params GUILayoutOption[] options)
        { return GUILayout.Button(I18n.T(text), options); }

        internal static bool Button(string text, GUIStyle style, params GUILayoutOption[] options)
        { return GUILayout.Button(I18n.T(text), style, options); }

        internal static bool Button(GUIContent content, GUIStyle style, params GUILayoutOption[] options)
        {
            if (content != null && !string.IsNullOrEmpty(content.text))
                return GUILayout.Button(new GUIContent(I18n.T(content.text), content.image, content.tooltip), style, options);
            return GUILayout.Button(content, style, options);
        }

        internal static bool Button(GUIContent content, params GUILayoutOption[] options)
        {
            if (content != null && !string.IsNullOrEmpty(content.text))
                return GUILayout.Button(new GUIContent(I18n.T(content.text), content.image, content.tooltip), options);
            return GUILayout.Button(content, options);
        }

        // ---------- GUILayout.Toggle ----------
        internal static bool Toggle(bool value, string text, GUIStyle style, params GUILayoutOption[] options)
        { return GUILayout.Toggle(value, I18n.T(text), style, options); }

        // ---------- GUI.Label（绝对定位，入口按钮用） ----------
        internal static void GuiLabel(Rect position, string text, GUIStyle style)
        { GUI.Label(position, I18n.T(text), style); }
    }
}
