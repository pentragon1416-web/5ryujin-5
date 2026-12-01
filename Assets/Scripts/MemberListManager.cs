using System;
using System.Text;
using Cysharp.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;

public class MemberListManager : MonoBehaviour
{
    [Header("会員名簿表示")]
    [SerializeField]
    private TextMeshProUGUI memberListText;

    [Header("スクロール設定")]
    [SerializeField]
    private RectTransform contentRect;

    [SerializeField]
    private RectTransform viewportRect;

    [Tooltip("一覧の上下に設ける余白")]
    [SerializeField]
    private float verticalPadding = 30f;

    [Header("管理者ログイン")]
    [SerializeField]
    private TMP_InputField pinField;

    private MemberListData memberList;

    private const string SaveKey =
        "GoryujinMemberList";

    private const string HomeSceneName =
        "HomeScene";

    private const string AdminListSceneName =
        "AdminList";


    // ==================================================
    // 起動時
    // ==================================================
    private async void Start()
    {
        // --------------------------------------------------
        // まずローカル名簿を読み込む
        // VPS取得に失敗した場合の予備
        // --------------------------------------------------
        LoadMemberList();

        DisplayMemberList();

        // --------------------------------------------------
        // VPS / PostgreSQL の会員一覧を取得
        // --------------------------------------------------
        try
        {
            BackendMember[] ranking =
                await BackendApiClient
                    .GetRankingAsync(500);

            memberList =
                new MemberListData();

            if (ranking != null)
            {
                foreach (
                    BackendMember source
                    in ranking)
                {
                    if (source == null)
                    {
                        continue;
                    }

                    MemberData member =
                        new MemberData(
                            source.memberId,
                            source.nickname,
                            ""
                        );

                    member.Rating =
                        source.rating;

                    member.League =
                        source.league;

                    member.Wins =
                        source.wins;

                    member.Losses =
                        source.losses;

                    member.Games =
                        source.games;

                    member.RegistrationDate =
                        FormatBackendDate(
                            source.registeredAt
                        );

                    member.LastPlayedDate =
                        FormatBackendDate(
                            source.lastPlayedAt
                        );

                    memberList.Members.Add(
                        member
                    );
                }
            }

            SaveMemberList();
            DisplayMemberList();

            Debug.Log(
                "VPSから会員名簿を読み込みました。\n" +
                "登録会員数：" +
                memberList.Members.Count
            );
        }
        catch (Exception exception)
        {
            Debug.LogWarning(
                "VPSから会員名簿を取得できないため、" +
                "ローカル一覧を表示します。\n" +
                exception.Message
            );
        }

        // --------------------------------------------------
        // 管理者PIN入力欄を空にする
        // --------------------------------------------------
        if (pinField != null)
        {
            pinField.text = "";

            // PIN入力用
            pinField.contentType =
                TMP_InputField.ContentType.Password;

            pinField.ForceLabelUpdate();
        }
    }


    // ==================================================
    // Homeへ移動
    // ==================================================
    public void GoToHome()
    {
        SceneManager.LoadScene(
            HomeSceneName
        );
    }


    // ==================================================
    // 管理者ログイン
    //
    // Unity内部ではPINを判定しない。
    // VPSへPINを送り、
    // 正しければ30分有効の管理者トークンを受け取る。
    // ==================================================
    public async void AdminLogin()
    {
        if (pinField == null)
        {
            Debug.LogError(
                "PinField が設定されていません。"
            );

            return;
        }

        string enteredPin =
            pinField.text.Trim();

        if (string.IsNullOrWhiteSpace(
                enteredPin))
        {
            Debug.LogWarning(
                "管理者PINを入力してください。"
            );

            pinField.ActivateInputField();

            return;
        }

        try
        {
            // --------------------------------------------------
            // VPSへ管理者ログイン
            // --------------------------------------------------
            BackendAdminLoginResponse response =
                await BackendApiClient
                    .AdminLoginAsync(
                        enteredPin
                    );

            // PINをすぐ消す
            pinField.text = "";

            if (response == null ||
                string.IsNullOrWhiteSpace(
                    response.accessToken))
            {
                Debug.LogError(
                    "管理者ログイン応答が不正です。"
                );

                BackendAdminSession.Clear();

                return;
            }

            Debug.Log(
                "管理者ログインに成功しました。"
            );

            // --------------------------------------------------
            // 管理者会員名簿へ
            // --------------------------------------------------
            SceneManager.LoadScene(
                AdminListSceneName
            );
        }
        catch (BackendApiException exception)
        {
            pinField.text = "";

            // --------------------------------------------------
            // PIN違い
            // --------------------------------------------------
            if (exception.StatusCode == 401)
            {
                Debug.LogWarning(
                    "管理者PINが違います。"
                );
            }
            else
            {
                Debug.LogError(
                    "管理者ログインに失敗しました。\n" +
                    "HTTP Status: " +
                    exception.StatusCode +
                    "\n" +
                    exception.Message
                );
            }

            BackendAdminSession.Clear();

            pinField.ActivateInputField();
        }
        catch (Exception exception)
        {
            pinField.text = "";

            BackendAdminSession.Clear();

            Debug.LogError(
                "管理者ログイン中にエラーが発生しました。\n" +
                exception.Message
            );

            pinField.ActivateInputField();
        }
    }


    // ==================================================
    // ローカル会員名簿読込
    //
    // VPS取得失敗時の予備として残す
    // ==================================================
    private void LoadMemberList()
    {
        if (PlayerPrefs.HasKey(
                SaveKey))
        {
            string json =
                PlayerPrefs.GetString(
                    SaveKey
                );

            memberList =
                JsonUtility.FromJson<
                    MemberListData>(
                    json
                );

            if (memberList == null ||
                memberList.Members == null)
            {
                memberList =
                    new MemberListData();
            }

            Debug.Log(
                "ローカル会員名簿を読み込みました。\n" +
                "登録会員数：" +
                memberList.Members.Count
            );
        }
        else
        {
            memberList =
                new MemberListData();

            Debug.Log(
                "保存されているローカル会員名簿はありません。"
            );
        }
    }


    // ==================================================
    // VPSから取得した最新の会員名簿をローカルに保存
    // ==================================================
    private void SaveMemberList()
    {
        string json =
            JsonUtility.ToJson(
                memberList,
                true
            );

        PlayerPrefs.SetString(
            SaveKey,
            json
        );

        PlayerPrefs.Save();
    }


    // ==================================================
    // 会員名簿表示
    // ==================================================
    private void DisplayMemberList()
    {
        if (memberListText == null)
        {
            Debug.LogError(
                "MemberListText が設定されていません。"
            );

            return;
        }

        memberListText.richText =
            true;

        memberListText.fontStyle =
            FontStyles.Bold;

        StringBuilder builder =
            new StringBuilder();

        // --------------------------------------------------
        // 会員なし
        // --------------------------------------------------
        if (memberList == null ||
            memberList.Members == null ||
            memberList.Members.Count == 0)
        {
            builder.AppendLine(
                "登録会員はいません。"
            );

            memberListText.text =
                builder.ToString();

            UpdateContentHeight();

            return;
        }

        // --------------------------------------------------
        // 会員一覧
        // --------------------------------------------------
        for (int i = 0;
             i < memberList.Members.Count;
             i++)
        {
            MemberData member =
                memberList.Members[i];

            if (member == null)
            {
                continue;
            }

            string nickname =
                string.IsNullOrWhiteSpace(
                    member.Nickname)
                    ? "-"
                    : member.Nickname;

            string league =
                string.IsNullOrWhiteSpace(
                    member.League)
                    ? "-"
                    : member.League;

            builder.AppendLine(
                "<pos=30>" +
                (i + 1) +

                "<pos=100>" +
                nickname +

                "<pos=270>" +
                member.Rating +

                "<pos=370>" +
                league +

                "<pos=470>" +
                member.Wins +

                "<pos=570>" +
                member.Losses +

                "<pos=670>" +
                member.Games
            );
        }

        builder.AppendLine();

        builder.AppendLine(
            "登録会員数：" +
            memberList.Members.Count
        );

        memberListText.text =
            builder.ToString();

        UpdateContentHeight();
    }


    // ==================================================
    // Backendの日付を yyyy-MM-dd へ
    // ==================================================
    private string FormatBackendDate(
        string value)
    {
        if (string.IsNullOrWhiteSpace(
                value))
        {
            return "-";
        }

        if (DateTime.TryParse(
                value,
                out DateTime date))
        {
            return date.ToString(
                "yyyy-MM-dd"
            );
        }

        return value;
    }


    // ==================================================
    // Content高さ調整
    // ==================================================
    private void UpdateContentHeight()
    {
        if (memberListText == null)
        {
            return;
        }

        memberListText.ForceMeshUpdate();

        Canvas.ForceUpdateCanvases();

        float requiredHeight =
            memberListText.preferredHeight +
            verticalPadding;

        if (viewportRect != null)
        {
            requiredHeight =
                Mathf.Max(
                    requiredHeight,
                    viewportRect.rect.height
                );
        }

        if (contentRect != null)
        {
            contentRect
                .SetSizeWithCurrentAnchors(
                    RectTransform.Axis.Vertical,
                    requiredHeight
                );
        }

        memberListText
            .rectTransform
            .SetSizeWithCurrentAnchors(
                RectTransform.Axis.Vertical,
                requiredHeight
            );

        if (contentRect != null)
        {
            Vector2 position =
                contentRect
                    .anchoredPosition;

            position.y = 0f;

            contentRect
                .anchoredPosition =
                position;
        }
    }
}
