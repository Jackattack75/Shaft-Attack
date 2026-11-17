using System.IO;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

/// <summary>Temporary (Claude): writes every script compile and its errors to Assets/ShaftAttack/_ClaudeShots~/compile_log.txt.
/// Lives in its own assembly so it keeps working when the game scripts don't compile. Delete the folder when done.</summary>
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
        if (!Directory.Exists(dir)) return;
        int errors = 0;
        System.Text.StringBuilder sb = new System.Text.StringBuilder();
        foreach (CompilerMessage m in messages)
        {
            if (m.type != CompilerMessageType.Error) continue;
            errors++;
            sb.AppendLine("    " + m.file + ":" + m.line + " " + m.message);
        }
        File.AppendAllText(Path.Combine(dir, "compile_log.txt"),
            System.DateTime.Now.ToString("HH:mm:ss") + " " + Path.GetFileName(assembly) + " errors " + errors + "\n" + sb);
    }
}
