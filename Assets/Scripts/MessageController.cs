using UnityEngine;
using System.Collections;
using UnityEngine.UI;

public class MessageController : MonoBehaviour
{
    [Header("Message Objects")]
    public GameObject messagePanelObj;
    public GameObject messageTextObj;
    public GameObject goTitleButtonObj;

    [Header("Message Text")]
    public TMPro.TextMeshProUGUI messageText;

    private void Awake()
    {
        // The matching message is visual-only. Its large RectTransform must not
        // intercept clicks intended for controls such as the Cancel button.
        if (messageText != null)
        {
            messageText.raycastTarget = false;
        }

        if (messagePanelObj != null &&
            messagePanelObj.TryGetComponent(out Graphic panelGraphic))
        {
            panelGraphic.raycastTarget = false;
        }
    }

    // ==================================================
    // メッセージ表示
    // ==================================================
    public void ShowMessage(string msg)
    {
        if (messageText != null)
        {
            messageText.text = msg;
        }

        if (messagePanelObj != null)
        {
            messagePanelObj.SetActive(true);
        }

        if (messageTextObj != null)
        {
            messageTextObj.SetActive(true);
        }

        // 中央下部のHomeは使用しない
        if (goTitleButtonObj != null)
        {
            goTitleButtonObj.SetActive(false);
        }
    }

    // ==================================================
    // メッセージ表示
    // ※以前はHomeボタンも表示していたが、
    //   現在は右側HOMEを使用するため表示しない
    // ==================================================
    public void ShowMessageWithGoTitleButton(string msg)
    {
        if (messageText != null)
        {
            messageText.text = msg;
        }

        if (messagePanelObj != null)
        {
            messagePanelObj.SetActive(true);
        }

        if (messageTextObj != null)
        {
            messageTextObj.SetActive(true);
        }

        // 中央下部のHomeは表示しない
        if (goTitleButtonObj != null)
        {
            goTitleButtonObj.SetActive(false);
        }
    }

    // ==================================================
    // メッセージ非表示
    // ==================================================
    public void HideMessage()
    {
        if (messagePanelObj != null)
        {
            messagePanelObj.SetActive(false);
        }

        if (messageTextObj != null)
        {
            messageTextObj.SetActive(false);
        }

        if (goTitleButtonObj != null)
        {
            goTitleButtonObj.SetActive(false);
        }
    }

    // ==================================================
    // 一定時間後にメッセージを消す
    // ==================================================
    public void HideMessageAfterDelay(float delay)
    {
        StartCoroutine(HideMessageAfterDelayCoroutine(delay));
    }

    // ==================================================
    // 中央下部Homeは使用しない
    // ==================================================
    public void ShowGoTitleButton()
    {
        if (goTitleButtonObj != null)
        {
            goTitleButtonObj.SetActive(false);
        }
    }

    // ==================================================
    // Homeボタンを非表示
    // ==================================================
    public void HideGoTitleButton()
    {
        if (goTitleButtonObj != null)
        {
            goTitleButtonObj.SetActive(false);
        }
    }

    // ==================================================
    // 遅延非表示
    // ==================================================
    private IEnumerator HideMessageAfterDelayCoroutine(float delay)
    {
        yield return new WaitForSeconds(delay);

        HideMessage();
    }
}
