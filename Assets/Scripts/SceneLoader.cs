using UnityEngine;
using UnityEngine.SceneManagement;

public class SceneLoader : MonoBehaviour
{
    // ==================================================
    // HOME画面へ
    // ==================================================
    public void LoadHomeScene()
    {
        SceneManager.LoadScene(
            "HomeScene"
        );
    }


    // ==================================================
    // ネット対戦画面へ
    // NetworkSceneは使用せずMainSceneを使用
    // ==================================================
    public void LoadNetworkScene()
    {
        SceneManager.LoadScene(
            "MainScene"
        );
    }


    // ==================================================
    // ローカル対戦画面へ
    // ==================================================
    public void LoadLocalScene()
    {
        SceneManager.LoadScene(
            "MainScene"
        );
    }


    // ==================================================
    // 対戦登録画面へ
    // ==================================================
    // ==================================================
    // 会員登録画面へ
    // ==================================================
    public void LoadRegistration()
    {
        SceneManager.LoadScene(
            "Registration"
        );
    }


    // ==================================================
    // 会員名簿画面へ
    // ==================================================
    public void LoadMemberListScene()
    {
        SceneManager.LoadScene(
            "MemberList"
        );
    }


    // ==================================================
    // 観戦画面へ
    // ==================================================
    public void LoadObservation()
    {
        SceneManager.LoadScene(
            "Observation"
        );
    }


    // ==================================================
    // SceneTypeを使用した画面遷移
    // ==================================================
    public void LoadScene(
        SceneType sceneType
    )
    {
        switch (sceneType)
        {
            case SceneType.Home:
                SceneManager.LoadScene(
                    "HomeScene"
                );
                break;

            case SceneType.Net:
                // NetworkSceneは使用せずMainSceneへ
                SceneManager.LoadScene(
                    "MainScene"
                );
                break;

            case SceneType.Local:
                SceneManager.LoadScene(
                    "MainScene"
                );
                break;
        }
    }
}


// ==================================================
// 画面の種類
// ==================================================
public enum SceneType
{
    Home,
    Net,
    Local
}
