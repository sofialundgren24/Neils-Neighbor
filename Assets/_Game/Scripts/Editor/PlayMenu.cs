using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace NG.EditorTools
{
    /// <summary>NG → Starta spelet: öppnar spelscenen och trycker Play, oavsett vilken scen som är öppen.</summary>
    public static class PlayMenu
    {
        const string ScenePath = "Assets/_Game/Scenes/Game.unity";

        [MenuItem("NG/Starta spelet", priority = -100)]
        public static void StartGame()
        {
            if (EditorApplication.isPlaying) return;
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath) == null)
            {
                Debug.LogError("[NG] Spelscenen saknas. Kör NG > Setup > Build Game (Everything) först.");
                return;
            }
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            EditorSceneManager.OpenScene(ScenePath);
            EditorApplication.EnterPlaymode();
        }
    }
}
