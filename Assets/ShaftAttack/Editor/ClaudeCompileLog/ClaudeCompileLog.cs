using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

/// <summary>TEMPORARY (Claude): writes every compile's errors to Assets/ShaftAttack/_ClaudeShots~/compile_log.txt so they
/// can be read remotely. Its own Editor-only assembly, so it still reports when the game's code doesn't compile.
/// Delete the folder after use.</summary>
[InitializeOnLoad]
public static class ClaudeCompileLog
{
    static ClaudeCompileLog()
    {
        CompilationPipeline.assemblyCompilationFinished -= Done;
        CompilationPipeline.assemblyCompilationFinished += Done;
    }

    private static void Done(string assembly, CompilerMessage[] messages)
    {
        string dir = Path.Combine(Application.dataPath, "ShaftAttack/_ClaudeShots~");
        Directory.CreateDirectory(dir);
        int errors = 0;
        StringBuilder b = new StringBuilder();
        foreach (CompilerMessage m in messages)
        {
            if (m.type != CompilerMessageType.Error) continue;
            errors++;
            b.Append("    " + m.file + ":" + m.line + " " + m.message + "\n");
        }
        File.AppendAllText(Path.Combine(dir, "compile_log.txt"),
                           System.DateTime.Now.ToString("HH:mm:ss") + " " + Path.GetFileName(assembly) + " errors " + errors + "\n" + b);
    }
}
