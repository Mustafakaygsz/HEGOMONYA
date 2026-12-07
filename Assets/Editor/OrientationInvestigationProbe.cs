using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;

// Temporary read-only diagnostic, removed after the orientation investigation.
[InitializeOnLoad]
static class OrientationInvestigationProbe
{
    static double nextRead;
    static string previous;
    static OrientationInvestigationProbe() { EditorApplication.update += Read; }
    static void Read()
    {
        if (EditorApplication.timeSinceStartup < nextRead || EditorApplication.isCompiling) return;
        nextRead = EditorApplication.timeSinceStartup + 3;
        var text = new StringBuilder();
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        var native = typeof(Screen).Assembly.GetType("UnityEngine.EditorScreen");
        text.AppendLine("play=" + EditorApplication.isPlaying + " orientation=" + Screen.orientation + " native=" + native.GetProperty("orientation", flags).GetValue(null));
        text.AppendLine("screen=" + Screen.width + "x" + Screen.height + " device=" + UnityEngine.Device.Screen.width + "x" + UnityEngine.Device.Screen.height);
        text.AppendLine("mobile=" + UnityEngine.Device.Application.isMobilePlatform + " settings=" + PlayerSettings.defaultInterfaceOrientation + " portraitAllowed=" + PlayerSettings.allowedAutorotateToPortrait + "/" + Screen.autorotateToPortrait);
        foreach (Camera camera in Object.FindObjectsOfType<Camera>())
            text.AppendLine(camera.name + " transform=" + camera.transform.eulerAngles + " aspect=" + camera.aspect + " target=" + camera.targetTexture + " projection=" + camera.projectionMatrix);
        var quad = GameObject.Find("Quad");
        if (quad != null) text.AppendLine("Quad rotation=" + quad.transform.eulerAngles + " scale=" + quad.transform.lossyScale);
        text.AppendLine("input orientation=" + Input.deviceOrientation + " remoteDevice=" + EditorSettings.unityRemoteDevice);
        foreach (EditorWindow window in Resources.FindObjectsOfTypeAll<EditorWindow>())
        {
            if (window.GetType().Name != "SimulatorWindow") continue;
            const BindingFlags instanceFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            text.AppendLine("Simulator state=" + window.GetType().GetField("m_State", instanceFlags)?.GetValue(window));
            object main = window.GetType().GetField("m_Main", instanceFlags)?.GetValue(window);
            object ui = main?.GetType().GetProperty("userInterface", instanceFlags)?.GetValue(main);
            if (ui != null) text.AppendLine("Simulator physical rotation=" + ui.GetType().GetProperty("Rotation", instanceFlags)?.GetValue(ui));
        }
        string result = text.ToString();
        if (result == previous) return;
        previous = result;
        Directory.CreateDirectory("tmp/orientation-investigation");
        File.AppendAllText("tmp/orientation-investigation/live.txt", result + "\n");
    }
}
