using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OtaStudio.Services
{
    public static class UnpackService
    {
        public static bool Run(string tool, string template, string source, string output, out string log)
        {
            if (string.IsNullOrWhiteSpace(tool) || !File.Exists(tool)) { log = "未配置有效的 lvdao-tool 可执行文件"; return false; }
            if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any()) { log = "解包输出目录非空，已停止以避免覆盖"; return false; }
            if (!template.Contains("{input}") || !template.Contains("{output}")) { log = "命令模板必须同时包含 {input} 与 {output}"; return false; }
            Directory.CreateDirectory(output);
            var arguments = Tokenize(template).Select(token => token.Replace("{input}", source).Replace("{output}", output).Replace("{tool}", tool));
            var info = new ProcessStartInfo
            {
                FileName = tool, Arguments = string.Join(" ", arguments.Select(Quote)), WorkingDirectory = Directory.GetParent(output).FullName,
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            var started = DateTime.UtcNow;
            try
            {
                using (var process = Process.Start(info))
                {
                    var stdout = process.StandardOutput.ReadToEndAsync();
                    var stderr = process.StandardError.ReadToEndAsync();
                    if (!process.WaitForExit(12 * 3600 * 1000))
                    {
                        try { process.Kill(); } catch { }
                        log = "lvdao-tool 运行超时"; return false;
                    }
                    var combined = (stdout.Result + "\n" + stderr.Result).Trim();
                    var allLines = combined.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                    var lines = allLines.Skip(Math.Max(0, allLines.Length - 50));
                    var seconds = (DateTime.UtcNow - started).TotalSeconds;
                    if (process.ExitCode != 0) { log = "工具退出码 " + process.ExitCode + "（" + seconds.ToString("F1") + " 秒）\n" + string.Join("\n", lines); return false; }
                    log = "解包完成（" + seconds.ToString("F1") + " 秒）\n" + string.Join("\n", lines); return true;
                }
            }
            catch (Exception error) { log = "无法运行解包工具：" + error.Message; return false; }
        }

        private static IEnumerable<string> Tokenize(string template)
        {
            foreach (Match match in Regex.Matches(template ?? "", "\"([^\"]*)\"|'([^']*)'|(\\S+)"))
                yield return match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value;
        }

        private static string Quote(string value)
        {
            return value.IndexOfAny(new[] { ' ', '\t' }) >= 0 ? "\"" + value.Replace("\"", "\\\"") + "\"" : value;
        }
    }
}
