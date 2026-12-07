using System;

namespace ExHyperV.Tools
{
    /// <summary>整理面向人的错误文本，不作为稳定的错误码或异常分类接口。</summary>
    internal static class FriendlyError
    {
        /// <summary>以兼容旧调用名的方式清理错误文本，保留可读信息而非只截取最后一句。</summary>
        /// <returns>清理后的错误文本。</returns>
        /// <param name="rawMessage">原始错误说明。</param>
        public static string LastSentence(string rawMessage)
            => Clean(rawMessage, Properties.Resources.Error_Unknown);

        /// <summary>去除错误文本中带 GUID 的括号注解、空行和重复行，展开 WMI 占位符并修复异常断行。</summary>
        /// <returns>整理后的文本，没有可提取行时使用原始文本的回退。</returns>
        /// <param name="rawMessage">原始错误说明，可包含多行。</param>
        public static string CleanLines(string rawMessage)
            => Clean(rawMessage, string.Empty);

        private static string Clean(string raw, string emptyFallback)
        {
            if (string.IsNullOrWhiteSpace(raw)) return emptyFallback;

            string formatted = CoreErrorPresenter.FormatWmiText(raw);
            if (string.IsNullOrWhiteSpace(formatted))
                return CoreErrorPresenter.CleanDisplayText(raw);

            return formatted.Replace("\n", Environment.NewLine, StringComparison.Ordinal);
        }
    }
}
