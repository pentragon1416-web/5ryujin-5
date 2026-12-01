using System;
using System.Text;
using Cysharp.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public class AdminMemberListManager : MonoBehaviour
{
    [Header("管理者用会員名簿表示")]
    [SerializeField]
    private TextMeshProUGUI memberListText;

    [Header("管理ボタン")]
    [SerializeField]
    private Button editButton;

    [SerializeField]
    private Button deleteButton;

    private MemberListData memberList;

    private const string MemberListSceneName =
        "MemberList";

    private ScrollRect scrollRect;
    private RectTransform contentRect;

    private int selectedMemberIndex = -1;

    private GameObject dialogRoot;


    // ==================================================
    // 起動時
    // ==================================================
    private async void Start()
    {
        memberList =
            new MemberListData();

        SetupScrollView();

        SetupMemberSelection();

        UpdateButtonState();

        if (memberListText != null)
        {
            memberListText.text =
                "会員名簿を読み込んでいます...";
        }

        // 管理者ログインを通らず直接このSceneを開いた場合
        if (!BackendAdminSession.IsLoggedIn)
        {
            Debug.LogWarning(
                "管理者ログイン情報がありません。"
            );
        }

        await LoadMemberListFromBackendAsync();

        DisplayMemberList();

        UpdateButtonState();
    }


    // ==================================================
    // VPSから会員一覧取得
    // ==================================================
    private async UniTask LoadMemberListFromBackendAsync()
    {
        try
        {
            BackendMember[] backendMembers =
                await BackendApiClient
                    .GetRankingAsync(500);

            memberList =
                new MemberListData();

            if (backendMembers == null)
            {
                Debug.LogWarning(
                    "VPSから会員名簿を取得できませんでした。"
                );

                return;
            }

            foreach (
                BackendMember backendMember
                in backendMembers)
            {
                if (backendMember == null)
                {
                    continue;
                }

                MemberData member =
                    new MemberData(
                        backendMember.memberId,
                        backendMember.nickname,
                        ""
                    );

                member.Rating =
                    backendMember.rating;

                member.League =
                    backendMember.league;

                member.Wins =
                    backendMember.wins;

                member.Losses =
                    backendMember.losses;

                member.Games =
                    backendMember.games;

                member.RegistrationDate =
                    FormatBackendDate(
                        backendMember.registeredAt
                    );

                member.LastPlayedDate =
                    FormatBackendDate(
                        backendMember.lastPlayedAt
                    );

                memberList.Members.Add(
                    member
                );
            }

            Debug.Log(
                "VPSから管理者用会員名簿を読み込みました。\n" +
                "登録会員数：" +
                memberList.Members.Count
            );
        }
        catch (BackendApiException ex)
        {
            Debug.LogError(
                "管理者用会員名簿の取得に失敗しました。\n" +
                "HTTP Status: " +
                ex.StatusCode +
                "\n" +
                ex.Message
            );

            if (memberListText != null)
            {
                memberListText.text =
                    "会員名簿の取得に失敗しました。";
            }
        }
        catch (Exception ex)
        {
            Debug.LogError(
                "管理者用会員名簿の取得中にエラーが発生しました。\n" +
                ex.Message
            );

            if (memberListText != null)
            {
                memberListText.text =
                    "会員名簿の取得に失敗しました。";
            }
        }
    }


    // ==================================================
    // Backend日付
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
    // MemberListへ戻る
    // ==================================================
    public void BackToMemberList()
    {
        CloseDialog();

        BackendApiClient.AdminLogout();

        SceneManager.LoadScene(
            MemberListSceneName
        );
    }


    // ==================================================
    // Edit
    // ==================================================
    public void EditSelectedMember()
    {
        if (!HasValidSelection())
        {
            Debug.LogWarning(
                "編集する会員を選択してください。"
            );

            return;
        }

        if (!BackendAdminSession.IsLoggedIn)
        {
            Debug.LogWarning(
                "管理者ログインが必要です。"
            );

            return;
        }

        MemberData member =
            memberList.Members[
                selectedMemberIndex
            ];

        ShowEditDialog(member);
    }


    // ==================================================
    // Delete
    // ==================================================
    public void DeleteSelectedMember()
    {
        if (!HasValidSelection())
        {
            Debug.LogWarning(
                "削除する会員を選択してください。"
            );

            return;
        }

        if (!BackendAdminSession.IsLoggedIn)
        {
            Debug.LogWarning(
                "管理者ログインが必要です。"
            );

            return;
        }

        MemberData member =
            memberList.Members[
                selectedMemberIndex
            ];

        ShowDeleteDialog(member);
    }


    // ==================================================
    // Editダイアログ
    // ==================================================
    private void ShowEditDialog(
        MemberData member)
    {
        CloseDialog();

        Canvas canvas =
            GetComponentInParent<Canvas>();

        if (canvas == null)
        {
            canvas =
                FindObjectOfType<Canvas>();
        }

        if (canvas == null)
        {
            Debug.LogError(
                "Canvasが見つかりません。"
            );

            return;
        }

        dialogRoot =
            CreateDialogBackground(
                canvas,
                "EditMemberDialog"
            );

        GameObject panel =
            CreatePanel(
                dialogRoot.transform,
                new Vector2(
                    500f,
                    340f
                )
            );

        CreateLabel(
            panel.transform,
            "会員編集",
            new Vector2(0f, 125f),
            new Vector2(440f, 45f),
            36f
        );

        CreateLabel(
            panel.transform,
            "Member ID : " +
            member.MemberId,
            new Vector2(0f, 82f),
            new Vector2(430f, 32f),
            24f
        );

        CreateLabel(
            panel.transform,
            "Nickname",
            new Vector2(-145f, 32f),
            new Vector2(130f, 35f),
            24f
        );

        TMP_InputField nicknameField =
            CreateInputField(
                panel.transform,
                new Vector2(55f, 32f),
                new Vector2(260f, 42f),
                "Nickname"
            );

        nicknameField.text =
            member.Nickname;

        nicknameField.characterLimit =
            8;

        CreateLabel(
            panel.transform,
            "New PIN",
            new Vector2(-145f, -28f),
            new Vector2(130f, 35f),
            24f
        );

        TMP_InputField pinField =
            CreateInputField(
                panel.transform,
                new Vector2(55f, -28f),
                new Vector2(260f, 42f),
                "4 digits"
            );

        pinField.contentType =
            TMP_InputField.ContentType.Pin;

        pinField.characterLimit =
            4;

        pinField.ForceLabelUpdate();

        TextMeshProUGUI messageText =
            CreateLabel(
                panel.transform,
                "",
                new Vector2(0f, -78f),
                new Vector2(430f, 35f),
                20f
            );

        Button saveButton =
            CreateButton(
                panel.transform,
                "Save",
                new Vector2(-90f, -125f),
                new Vector2(140f, 45f)
            );

        Button cancelButton =
            CreateButton(
                panel.transform,
                "Cancel",
                new Vector2(90f, -125f),
                new Vector2(140f, 45f)
            );

        saveButton.onClick.AddListener(
            () =>
            {
                SaveEditedMemberAsync(
                    member,
                    nicknameField,
                    pinField,
                    messageText,
                    saveButton
                ).Forget();
            }
        );

        cancelButton.onClick.AddListener(
            CloseDialog
        );

        nicknameField.Select();
        nicknameField.ActivateInputField();
    }


    // ==================================================
    // Edit保存
    // ==================================================
    private async UniTaskVoid SaveEditedMemberAsync(
        MemberData member,
        TMP_InputField nicknameField,
        TMP_InputField pinField,
        TextMeshProUGUI messageText,
        Button saveButton)
    {
        string nickname =
            nicknameField.text.Trim();

        string pin =
            pinField.text.Trim();

        if (nickname.Length < 1 ||
            nickname.Length > 8)
        {
            messageText.text =
                "Nicknameは1～8文字です。";

            return;
        }

        if (!IsFourDigitPin(pin))
        {
            messageText.text =
                "PINは4桁の数字です。";

            return;
        }

        saveButton.interactable =
            false;

        messageText.text =
            "保存しています...";

        try
        {
            BackendMember updated =
                await BackendApiClient
                    .AdminUpdateMemberAsync(
                        member.MemberId,
                        nickname,
                        pin
                    );

            Debug.Log(
                "会員を編集しました。\n" +
                updated.memberId +
                " / " +
                updated.nickname
            );

            string selectedId =
                member.MemberId;

            CloseDialog();

            await ReloadMemberListAsync(
                selectedId
            );
        }
        catch (BackendApiException ex)
        {
            saveButton.interactable =
                true;

            if (ex.StatusCode == 401)
            {
                messageText.text =
                    "管理者ログインの有効期限が切れました。";

                UpdateButtonState();
            }
            else if (ex.StatusCode == 409)
            {
                messageText.text =
                    "そのNicknameは既に使用されています。";
            }
            else
            {
                messageText.text =
                    "編集に失敗しました。";

                Debug.LogError(
                    "会員編集APIエラー\n" +
                    "HTTP Status: " +
                    ex.StatusCode +
                    "\n" +
                    ex.Message
                );
            }
        }
        catch (Exception ex)
        {
            saveButton.interactable =
                true;

            messageText.text =
                "編集に失敗しました。";

            Debug.LogError(
                "会員編集エラー\n" +
                ex.Message
            );
        }
    }


    // ==================================================
    // Delete確認ダイアログ
    // ==================================================
    private void ShowDeleteDialog(
        MemberData member)
    {
        CloseDialog();

        Canvas canvas =
            GetComponentInParent<Canvas>();

        if (canvas == null)
        {
            canvas =
                FindObjectOfType<Canvas>();
        }

        if (canvas == null)
        {
            Debug.LogError(
                "Canvasが見つかりません。"
            );

            return;
        }

        dialogRoot =
            CreateDialogBackground(
                canvas,
                "DeleteMemberDialog"
            );

        GameObject panel =
            CreatePanel(
                dialogRoot.transform,
                new Vector2(
                    500f,
                    270f
                )
            );

        CreateLabel(
            panel.transform,
            "会員削除",
            new Vector2(0f, 90f),
            new Vector2(440f, 45f),
            36f
        );

        CreateLabel(
            panel.transform,
            member.Nickname +
            "\n" +
            member.MemberId +
            "\n\nこの会員を削除しますか？",
            new Vector2(0f, 20f),
            new Vector2(440f, 110f),
            26f
        );

        TextMeshProUGUI messageText =
            CreateLabel(
                panel.transform,
                "",
                new Vector2(0f, -62f),
                new Vector2(430f, 30f),
                20f
            );

        Button deleteConfirmButton =
            CreateButton(
                panel.transform,
                "Delete",
                new Vector2(-90f, -100f),
                new Vector2(140f, 45f)
            );

        Button cancelButton =
            CreateButton(
                panel.transform,
                "Cancel",
                new Vector2(90f, -100f),
                new Vector2(140f, 45f)
            );

        deleteConfirmButton.onClick.AddListener(
            () =>
            {
                DeleteMemberAsync(
                    member,
                    messageText,
                    deleteConfirmButton
                ).Forget();
            }
        );

        cancelButton.onClick.AddListener(
            CloseDialog
        );
    }


    // ==================================================
    // Delete実行
    // ==================================================
    private async UniTaskVoid DeleteMemberAsync(
        MemberData member,
        TextMeshProUGUI messageText,
        Button deleteButtonInDialog)
    {
        deleteButtonInDialog.interactable =
            false;

        messageText.text =
            "処理しています...";

        try
        {
            BackendAdminDeleteMemberResponse response =
                await BackendApiClient
                    .AdminDeleteMemberAsync(
                        member.MemberId
                    );

            if (response != null)
            {
                Debug.Log(
                    "会員削除処理完了\n" +
                    "Member ID: " +
                    response.memberId +
                    "\nResult: " +
                    response.result
                );
            }

            CloseDialog();

            selectedMemberIndex =
                -1;

            await ReloadMemberListAsync(
                null
            );
        }
        catch (BackendApiException ex)
        {
            deleteButtonInDialog.interactable =
                true;

            if (ex.StatusCode == 401)
            {
                messageText.text =
                    "管理者ログインの有効期限が切れました。";

                UpdateButtonState();
            }
            else
            {
                messageText.text =
                    "削除に失敗しました。";

                Debug.LogError(
                    "会員削除APIエラー\n" +
                    "HTTP Status: " +
                    ex.StatusCode +
                    "\n" +
                    ex.Message
                );
            }
        }
        catch (Exception ex)
        {
            deleteButtonInDialog.interactable =
                true;

            messageText.text =
                "削除に失敗しました。";

            Debug.LogError(
                "会員削除エラー\n" +
                ex.Message
            );
        }
    }


    // ==================================================
    // VPSから再読込
    // ==================================================
    private async UniTask ReloadMemberListAsync(
        string keepSelectedMemberId)
    {
        selectedMemberIndex =
            -1;

        await LoadMemberListFromBackendAsync();

        if (!string.IsNullOrWhiteSpace(
                keepSelectedMemberId) &&
            memberList != null &&
            memberList.Members != null)
        {
            for (int i = 0;
                 i < memberList.Members.Count;
                 i++)
            {
                MemberData member =
                    memberList.Members[i];

                if (member != null &&
                    member.MemberId ==
                    keepSelectedMemberId)
                {
                    selectedMemberIndex =
                        i;

                    break;
                }
            }
        }

        DisplayMemberList();

        UpdateButtonState();
    }


    // ==================================================
    // PINチェック
    // ==================================================
    private bool IsFourDigitPin(
        string pin)
    {
        if (pin == null ||
            pin.Length != 4)
        {
            return false;
        }

        for (int i = 0;
             i < pin.Length;
             i++)
        {
            if (pin[i] < '0' ||
                pin[i] > '9')
            {
                return false;
            }
        }

        return true;
    }


    // ==================================================
    // 会員行クリック設定
    // ==================================================
    private void SetupMemberSelection()
    {
        if (memberListText == null)
        {
            return;
        }

        memberListText.raycastTarget =
            true;

        AdminMemberListClickHandler handler =
            memberListText
                .GetComponent<
                    AdminMemberListClickHandler>();

        if (handler == null)
        {
            handler =
                memberListText.gameObject
                    .AddComponent<
                        AdminMemberListClickHandler>();
        }

        handler.Initialize(
            this,
            memberListText
        );
    }


    // ==================================================
    // 会員選択
    // ==================================================
    public void SelectMember(
        int memberIndex)
    {
        if (memberList == null ||
            memberList.Members == null ||
            memberIndex < 0 ||
            memberIndex >=
                memberList.Members.Count)
        {
            return;
        }

        selectedMemberIndex =
            memberIndex;

        DisplayMemberList();

        UpdateButtonState();

        Debug.Log(
            "選択中の会員：" +
            memberList
                .Members[selectedMemberIndex]
                .Nickname
        );
    }


    // ==================================================
    // 選択確認
    // ==================================================
    private bool HasValidSelection()
    {
        return
            memberList != null &&
            memberList.Members != null &&
            selectedMemberIndex >= 0 &&
            selectedMemberIndex <
                memberList.Members.Count;
    }


    // ==================================================
    // Edit / Delete ボタン状態
    // ==================================================
    private void UpdateButtonState()
    {
        bool enabled =
            HasValidSelection() &&
            BackendAdminSession.IsLoggedIn;

        if (editButton != null)
        {
            editButton.interactable =
                enabled;
        }

        if (deleteButton != null)
        {
            deleteButton.interactable =
                enabled;
        }
    }


    // ==================================================
    // Scroll View設定
    // ==================================================
    private void SetupScrollView()
    {
        if (memberListText == null)
        {
            Debug.LogError(
                "MemberListText が設定されていません。"
            );

            return;
        }

        scrollRect =
            memberListText
                .GetComponentInParent<
                    ScrollRect>();

        if (scrollRect != null)
        {
            contentRect =
                memberListText
                    .transform.parent
                    as RectTransform;

            ConfigureExistingScrollView();

            return;
        }

        CreateScrollView();
    }


    // ==================================================
    // 既存Scroll View
    // ==================================================
    private void ConfigureExistingScrollView()
    {
        if (scrollRect == null)
        {
            return;
        }

        scrollRect.horizontal =
            false;

        scrollRect.vertical =
            true;

        scrollRect.movementType =
            ScrollRect.MovementType.Clamped;

        scrollRect.inertia =
            true;

        scrollRect.decelerationRate =
            0.135f;

        scrollRect.scrollSensitivity =
            45f;

        if (scrollRect.viewport == null)
        {
            RectMask2D mask =
                scrollRect
                    .GetComponentInChildren<
                        RectMask2D>();

            if (mask != null)
            {
                scrollRect.viewport =
                    mask.GetComponent<
                        RectTransform>();
            }
        }

        if (scrollRect.content == null &&
            contentRect != null)
        {
            scrollRect.content =
                contentRect;
        }

        ConfigureMemberListText();
    }


    // ==================================================
    // Scroll View自動作成
    // ==================================================
    private void CreateScrollView()
    {
        Canvas canvas =
            memberListText
                .GetComponentInParent<
                    Canvas>();

        if (canvas == null)
        {
            Debug.LogError(
                "Canvas が見つかりません。"
            );

            return;
        }

        GameObject scrollViewObject =
            new GameObject(
                "MemberScrollView",
                typeof(RectTransform),
                typeof(ScrollRect)
            );

        RectTransform scrollViewRect =
            scrollViewObject
                .GetComponent<
                    RectTransform>();

        scrollViewRect.SetParent(
            canvas.transform,
            false
        );

        scrollViewRect.anchorMin =
            new Vector2(
                0.5f,
                0.5f
            );

        scrollViewRect.anchorMax =
            new Vector2(
                0.5f,
                0.5f
            );

        scrollViewRect.pivot =
            new Vector2(
                0.5f,
                0.5f
            );

        scrollViewRect.sizeDelta =
            new Vector2(
                820f,
                360f
            );

        scrollViewRect.anchoredPosition =
            new Vector2(
                0f,
                -30f
            );

        scrollRect =
            scrollViewObject
                .GetComponent<
                    ScrollRect>();

        scrollRect.horizontal =
            false;

        scrollRect.vertical =
            true;

        scrollRect.movementType =
            ScrollRect.MovementType.Clamped;

        scrollRect.inertia =
            true;

        scrollRect.decelerationRate =
            0.135f;

        scrollRect.scrollSensitivity =
            45f;


        // Viewport
        GameObject viewportObject =
            new GameObject(
                "Viewport",
                typeof(RectTransform),
                typeof(Image),
                typeof(RectMask2D)
            );

        RectTransform viewportRect =
            viewportObject
                .GetComponent<
                    RectTransform>();

        viewportRect.SetParent(
            scrollViewRect,
            false
        );

        viewportRect.anchorMin =
            Vector2.zero;

        viewportRect.anchorMax =
            Vector2.one;

        viewportRect.offsetMin =
            Vector2.zero;

        viewportRect.offsetMax =
            Vector2.zero;

        Image viewportImage =
            viewportObject
                .GetComponent<Image>();

        viewportImage.color =
            new Color(
                1f,
                1f,
                1f,
                0f
            );

        viewportImage.raycastTarget =
            true;


        // Content
        GameObject contentObject =
            new GameObject(
                "Content",
                typeof(RectTransform)
            );

        contentRect =
            contentObject
                .GetComponent<
                    RectTransform>();

        contentRect.SetParent(
            viewportRect,
            false
        );

        contentRect.anchorMin =
            new Vector2(
                0f,
                1f
            );

        contentRect.anchorMax =
            new Vector2(
                1f,
                1f
            );

        contentRect.pivot =
            new Vector2(
                0.5f,
                1f
            );

        contentRect.anchoredPosition =
            Vector2.zero;

        contentRect.sizeDelta =
            new Vector2(
                0f,
                100f
            );

        scrollRect.viewport =
            viewportRect;

        scrollRect.content =
            contentRect;


        RectTransform textRect =
            memberListText.rectTransform;

        textRect.SetParent(
            contentRect,
            false
        );

        ConfigureMemberListText();
    }


    // ==================================================
    // MemberListText設定
    // ==================================================
    private void ConfigureMemberListText()
    {
        if (memberListText == null)
        {
            return;
        }

        RectTransform textRect =
            memberListText.rectTransform;

        textRect.anchorMin =
            new Vector2(
                0f,
                1f
            );

        textRect.anchorMax =
            new Vector2(
                1f,
                1f
            );

        textRect.pivot =
            new Vector2(
                0.5f,
                1f
            );

        textRect.anchoredPosition =
            Vector2.zero;

        textRect.sizeDelta =
            new Vector2(
                -20f,
                100f
            );

        memberListText.richText =
            true;

        memberListText.fontStyle =
            FontStyles.Bold;

        memberListText.enableWordWrapping =
            false;

        memberListText.overflowMode =
            TextOverflowModes.Overflow;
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

        memberListText.enableWordWrapping =
            false;

        memberListText.overflowMode =
            TextOverflowModes.Overflow;

        StringBuilder builder =
            new StringBuilder();

        if (memberList == null ||
            memberList.Members == null ||
            memberList.Members.Count == 0)
        {
            builder.AppendLine(
                "登録会員はいません。"
            );

            memberListText.text =
                builder.ToString();

            ResizeContentToText();

            return;
        }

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

            string memberId =
                string.IsNullOrWhiteSpace(
                    member.MemberId)
                    ? "-"
                    : member.MemberId;

            string registrationDate =
                string.IsNullOrWhiteSpace(
                    member.RegistrationDate)
                    ? "-"
                    : member.RegistrationDate;

            string lastPlayedDate =
                string.IsNullOrWhiteSpace(
                    member.LastPlayedDate)
                    ? "-"
                    : member.LastPlayedDate;

            bool isSelected =
                i == selectedMemberIndex;

            builder.Append(
                "<link=\"" +
                i +
                "\">"
            );

            if (isSelected)
            {
                builder.Append(
                    "<b><color=#FF9800>"
                );
            }
            else
            {
                builder.Append(
                    "<color=#FFFFFF>"
                );
            }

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

            builder.Append(
                "<voffset=0.15em>" +
                "<size=75%>" +

                "<pos=100>ID: " +
                memberId +

                "<pos=315>Reg: " +
                registrationDate +

                "<pos=530>Last: " +
                lastPlayedDate +

                "</size>" +
                "<voffset=0em>"
            );

            if (isSelected)
            {
                builder.AppendLine(
                    "</color></b></link>"
                );
            }
            else
            {
                builder.AppendLine(
                    "</color></link>"
                );
            }
        }

        builder.AppendLine(
            "登録会員数：" +
            memberList.Members.Count
        );

        memberListText.text =
            builder.ToString();

        ResizeContentToText();
    }


    // ==================================================
    // Content高さ
    // ==================================================
    private void ResizeContentToText()
    {
        if (memberListText == null ||
            contentRect == null)
        {
            return;
        }

        memberListText.ForceMeshUpdate();

        Canvas.ForceUpdateCanvases();

        float preferredHeight =
            memberListText.preferredHeight +
            40f;

        if (scrollRect != null &&
            scrollRect.viewport != null)
        {
            float viewportHeight =
                scrollRect.viewport.rect.height;

            preferredHeight =
                Mathf.Max(
                    preferredHeight,
                    viewportHeight + 1f
                );
        }

        memberListText.rectTransform
            .SetSizeWithCurrentAnchors(
                RectTransform.Axis.Vertical,
                preferredHeight
            );

        contentRect
            .SetSizeWithCurrentAnchors(
                RectTransform.Axis.Vertical,
                preferredHeight
            );

        contentRect.anchoredPosition =
            Vector2.zero;

        if (scrollRect != null)
        {
            scrollRect.StopMovement();

            scrollRect.verticalNormalizedPosition =
                1f;
        }
    }


    // ==================================================
    // ダイアログ背景
    // ==================================================
    private GameObject CreateDialogBackground(
        Canvas canvas,
        string objectName)
    {
        GameObject root =
            new GameObject(
                objectName,
                typeof(RectTransform),
                typeof(Image)
            );

        RectTransform rect =
            root.GetComponent<
                RectTransform>();

        rect.SetParent(
            canvas.transform,
            false
        );

        rect.anchorMin =
            Vector2.zero;

        rect.anchorMax =
            Vector2.one;

        rect.offsetMin =
            Vector2.zero;

        rect.offsetMax =
            Vector2.zero;

        Image image =
            root.GetComponent<Image>();

        image.color =
            new Color(
                0f,
                0f,
                0f,
                0.55f
            );

        image.raycastTarget =
            true;

        root.transform.SetAsLastSibling();

        return root;
    }


    // ==================================================
    // ダイアログPanel
    // ==================================================
    private GameObject CreatePanel(
        Transform parent,
        Vector2 size)
    {
        GameObject panel =
            new GameObject(
                "Panel",
                typeof(RectTransform),
                typeof(Image)
            );

        RectTransform rect =
            panel.GetComponent<
                RectTransform>();

        rect.SetParent(
            parent,
            false
        );

        rect.anchorMin =
            new Vector2(
                0.5f,
                0.5f
            );

        rect.anchorMax =
            new Vector2(
                0.5f,
                0.5f
            );

        rect.pivot =
            new Vector2(
                0.5f,
                0.5f
            );

        rect.sizeDelta =
            size;

        rect.anchoredPosition =
            Vector2.zero;

        Image image =
            panel.GetComponent<Image>();

        image.color =
            new Color(
                0.08f,
                0.35f,
                0.12f,
                1f
            );

        return panel;
    }


    // ==================================================
    // Label
    // ==================================================
    private TextMeshProUGUI CreateLabel(
        Transform parent,
        string text,
        Vector2 position,
        Vector2 size,
        float fontSize)
    {
        GameObject obj =
            new GameObject(
                "Label",
                typeof(RectTransform),
                typeof(TextMeshProUGUI)
            );

        RectTransform rect =
            obj.GetComponent<
                RectTransform>();

        rect.SetParent(
            parent,
            false
        );

        rect.anchorMin =
            new Vector2(
                0.5f,
                0.5f
            );

        rect.anchorMax =
            new Vector2(
                0.5f,
                0.5f
            );

        rect.sizeDelta =
            size;

        rect.anchoredPosition =
            position;

        TextMeshProUGUI label =
            obj.GetComponent<
                TextMeshProUGUI>();

        if (memberListText != null)
        {
            label.font = memberListText.font;
        }

        label.text =
            text;

        label.fontSize =
            fontSize;

        label.alignment =
            TextAlignmentOptions.Center;

        label.color =
            Color.white;

        label.raycastTarget =
            false;

        return label;
    }


    // ==================================================
    // TMP InputField
    // ==================================================
    private TMP_InputField CreateInputField(
        Transform parent,
        Vector2 position,
        Vector2 size,
        string placeholderText)
    {
        GameObject root =
            new GameObject(
                "InputField",
                typeof(RectTransform),
                typeof(Image),
                typeof(TMP_InputField)
            );

        RectTransform rect =
            root.GetComponent<
                RectTransform>();

        rect.SetParent(
            parent,
            false
        );

        rect.anchorMin =
            new Vector2(
                0.5f,
                0.5f
            );

        rect.anchorMax =
            new Vector2(
                0.5f,
                0.5f
            );

        rect.sizeDelta =
            size;

        rect.anchoredPosition =
            position;

        Image image =
            root.GetComponent<Image>();

        image.color =
            Color.white;


        // Text Area
        GameObject textArea =
            new GameObject(
                "Text Area",
                typeof(RectTransform),
                typeof(RectMask2D)
            );

        RectTransform textAreaRect =
            textArea.GetComponent<
                RectTransform>();

        textAreaRect.SetParent(
            root.transform,
            false
        );

        textAreaRect.anchorMin =
            Vector2.zero;

        textAreaRect.anchorMax =
            Vector2.one;

        textAreaRect.offsetMin =
            new Vector2(
                10f,
                5f
            );

        textAreaRect.offsetMax =
            new Vector2(
                -10f,
                -5f
            );


        // Placeholder
        GameObject placeholderObject =
            new GameObject(
                "Placeholder",
                typeof(RectTransform),
                typeof(TextMeshProUGUI)
            );

        RectTransform placeholderRect =
            placeholderObject
                .GetComponent<
                    RectTransform>();

        placeholderRect.SetParent(
            textArea.transform,
            false
        );

        placeholderRect.anchorMin =
            Vector2.zero;

        placeholderRect.anchorMax =
            Vector2.one;

        placeholderRect.offsetMin =
            Vector2.zero;

        placeholderRect.offsetMax =
            Vector2.zero;

        TextMeshProUGUI placeholder =
            placeholderObject
                .GetComponent<
                    TextMeshProUGUI>();

        placeholder.text =
            placeholderText;

        placeholder.fontSize =
            23f;

        placeholder.fontStyle =
            FontStyles.Italic;

        placeholder.color =
            new Color(
                0.4f,
                0.4f,
                0.4f,
                0.7f
            );

        placeholder.alignment =
            TextAlignmentOptions.MidlineLeft;


        // Text
        GameObject textObject =
            new GameObject(
                "Text",
                typeof(RectTransform),
                typeof(TextMeshProUGUI)
            );

        RectTransform textRect =
            textObject.GetComponent<
                RectTransform>();

        textRect.SetParent(
            textArea.transform,
            false
        );

        textRect.anchorMin =
            Vector2.zero;

        textRect.anchorMax =
            Vector2.one;

        textRect.offsetMin =
            Vector2.zero;

        textRect.offsetMax =
            Vector2.zero;

        TextMeshProUGUI text =
            textObject.GetComponent<
                TextMeshProUGUI>();

        text.fontSize =
            26f;

        text.color =
            Color.black;

        text.alignment =
            TextAlignmentOptions.MidlineLeft;


        TMP_InputField input =
            root.GetComponent<
                TMP_InputField>();

        input.textViewport =
            textAreaRect;

        input.textComponent =
            text;

        input.placeholder =
            placeholder;

        input.lineType =
            TMP_InputField.LineType.SingleLine;

        return input;
    }


    // ==================================================
    // Button
    // ==================================================
    private Button CreateButton(
        Transform parent,
        string caption,
        Vector2 position,
        Vector2 size)
    {
        GameObject obj =
            new GameObject(
                caption + "Button",
                typeof(RectTransform),
                typeof(Image),
                typeof(Button)
            );

        RectTransform rect =
            obj.GetComponent<
                RectTransform>();

        rect.SetParent(
            parent,
            false
        );

        rect.anchorMin =
            new Vector2(
                0.5f,
                0.5f
            );

        rect.anchorMax =
            new Vector2(
                0.5f,
                0.5f
            );

        rect.sizeDelta =
            size;

        rect.anchoredPosition =
            position;

        Image image =
            obj.GetComponent<Image>();

        image.color =
            Color.white;

        Button button =
            obj.GetComponent<Button>();

        button.targetGraphic =
            image;


        GameObject labelObject =
            new GameObject(
                "Text",
                typeof(RectTransform),
                typeof(TextMeshProUGUI)
            );

        RectTransform labelRect =
            labelObject.GetComponent<
                RectTransform>();

        labelRect.SetParent(
            obj.transform,
            false
        );

        labelRect.anchorMin =
            Vector2.zero;

        labelRect.anchorMax =
            Vector2.one;

        labelRect.offsetMin =
            Vector2.zero;

        labelRect.offsetMax =
            Vector2.zero;

        TextMeshProUGUI label =
            labelObject.GetComponent<
                TextMeshProUGUI>();

        label.text =
            caption;

        label.fontSize =
            26f;

        label.color =
            Color.black;

        label.alignment =
            TextAlignmentOptions.Center;

        label.raycastTarget =
            false;

        return button;
    }


    // ==================================================
    // ダイアログを閉じる
    // ==================================================
    private void CloseDialog()
    {
        if (dialogRoot != null)
        {
            Destroy(
                dialogRoot
            );

            dialogRoot =
                null;
        }
    }
}


// ==================================================
// 会員行クリック判定
// ==================================================
public class AdminMemberListClickHandler :
    MonoBehaviour,
    IPointerClickHandler
{
    private AdminMemberListManager manager;
    private TextMeshProUGUI targetText;

    public void Initialize(
        AdminMemberListManager owner,
        TextMeshProUGUI text)
    {
        manager =
            owner;

        targetText =
            text;
    }

    public void OnPointerClick(
        PointerEventData eventData)
    {
        if (manager == null ||
            targetText == null)
        {
            return;
        }

        Camera uiCamera =
            null;

        Canvas canvas =
            targetText.canvas;

        if (canvas != null &&
            canvas.renderMode !=
                RenderMode.ScreenSpaceOverlay)
        {
            uiCamera =
                canvas.worldCamera;

            if (uiCamera == null)
            {
                uiCamera =
                    Camera.main;
            }
        }

        targetText.ForceMeshUpdate();

        int linkIndex =
            TMP_TextUtilities
                .FindIntersectingLink(
                    targetText,
                    eventData.position,
                    uiCamera
                );

        if (linkIndex < 0)
        {
            int characterIndex =
                TMP_TextUtilities
                    .FindIntersectingCharacter(
                        targetText,
                        eventData.position,
                        uiCamera,
                        true
                    );

            if (characterIndex >= 0)
            {
                for (int i = 0;
                     i <
                     targetText
                         .textInfo
                         .linkCount;
                     i++)
                {
                    TMP_LinkInfo candidate =
                        targetText
                            .textInfo
                            .linkInfo[i];

                    int first =
                        candidate
                            .linkTextfirstCharacterIndex;

                    int last =
                        first +
                        candidate
                            .linkTextLength;

                    if (characterIndex >= first &&
                        characterIndex < last)
                    {
                        linkIndex =
                            i;

                        break;
                    }
                }
            }
        }

        if (linkIndex < 0)
        {
            Debug.LogWarning(
                "会員行を判定できませんでした。文字の上をクリックしてください。"
            );

            return;
        }

        TMP_LinkInfo linkInfo =
            targetText
                .textInfo
                .linkInfo[linkIndex];

        if (int.TryParse(
                linkInfo.GetLinkID(),
                out int memberIndex))
        {
            manager.SelectMember(
                memberIndex
            );
        }
    }
}
