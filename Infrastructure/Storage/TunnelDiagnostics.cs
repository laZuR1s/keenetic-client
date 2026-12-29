using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;

namespace KeeneticClients;

// Диагностика включается на 30 минут файлом tunnel-debug.flag рядом с EXE.
// Не записываем сообщения исключений, ответы API, ключи и пути к профилям.
internal static class TunnelDiagnostics
{
    [System.Diagnostics.Conditional("DEBUG")]
    internal static void Log(string stage, Exception? error=null, [CallerLineNumber] int line=0)
    {
        try
        {
            var marker = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath!)!, "tunnel-debug.flag");
            if (!File.Exists(marker) || DateTime.UtcNow-File.GetLastWriteTimeUtc(marker)>TimeSpan.FromMinutes(30)) return;
            var log=Path.ChangeExtension(marker,"log");
            var status=(error as HttpRequestException)?.StatusCode;
            File.AppendAllText(log,$"{DateTimeOffset.Now:O} {stage} line={line} {error?.GetType().Name} {status}\n");
        }
        catch (Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) { }
    }
}
