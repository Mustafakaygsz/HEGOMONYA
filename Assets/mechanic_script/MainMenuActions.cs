using UnityEngine;
using UnityEngine.SceneManagement;

public sealed class MainMenuActions : MonoBehaviour
{
    public void OyunaBasla()
    {
        const string scenePath = "Assets/Scenes/SampleScene.unity";

        if (!Application.CanStreamedLevelBeLoaded(scenePath))
        {
            Debug.LogError("Oyun sahnesi yüklenemiyor. SampleScene sahnesini Build Settings listesine ekleyin.", this);
            return;
        }

        Time.timeScale = 1f;
        SceneManager.LoadScene(scenePath, LoadSceneMode.Single);
    }

    public void AnaMenuyeDon()
    {
        const string scenePath = "Assets/Scenes/AnaMenu.unity";

        if (!Application.CanStreamedLevelBeLoaded(scenePath))
        {
            Debug.LogError("Ana menü sahnesi yüklenemiyor. AnaMenu sahnesini Build Settings listesine ekleyin.", this);
            return;
        }

        Time.timeScale = 1f;
        SceneManager.LoadScene(scenePath, LoadSceneMode.Single);
    }
}
