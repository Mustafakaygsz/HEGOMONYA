using UnityEngine;
using UnityEngine.SceneManagement;

public sealed class ReturnToMainMenu : MonoBehaviour
{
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
