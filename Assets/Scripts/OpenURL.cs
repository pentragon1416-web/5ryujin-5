using System.Runtime.InteropServices;
using UnityEngine;

public class OpenURL : MonoBehaviour
{
    public string url = "https://5ryujin.com";

    #if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")]
        private static extern void OpenNewTab(string url);

        [DllImport("__Internal")]
        private static extern void NavigateCurrentPage(string url);
    #endif

    public void Open()
    {
        #if UNITY_WEBGL && !UNITY_EDITOR
                OpenNewTab(url);
        #else
                Application.OpenURL(url);
        #endif
    }

    public void OpenCurrentPage()
    {
        #if UNITY_WEBGL && !UNITY_EDITOR
                NavigateCurrentPage(url);
        #else
                Application.OpenURL(url);
        #endif
    }
}
