using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public class MemberRegistrationManager : MonoBehaviour
{
    // AdminListから編集する会員のIDを受け取る
    public static string PendingEditMemberId = "";

    [Header("Member input")]
    [SerializeField] private TMP_InputField nameField;
    [SerializeField] private TMP_InputField pinField;

    [Header("Registration button")]
    [SerializeField] private Button registerButton;

    private MemberListData memberList;
    private string editingMemberId = "";

    private const string SaveKey = "GoryujinMemberList";
    private const string MemberListSceneName = "MemberList";


    // ==================================================
    // 起動時
    // ==================================================
    private void Start()
    {
        LoadMemberList();

        // 旧形式（M + 7桁）を新形式（M + 5桁）へ変換する
        NormalizeMemberIds();

        // 編集要求はこの画面で一度だけ受け取る
        editingMemberId = PendingEditMemberId;
        PendingEditMemberId = "";

        PrepareEditMode();

        if (registerButton != null)
        {
            registerButton.onClick.AddListener(
                RegisterMember
            );

            // 登録人数による制限は設けない
            registerButton.interactable = true;
        }
        else
        {
            Debug.LogError(
                "RegisterButton is not assigned."
            );
        }

        if (nameField == null)
        {
            Debug.LogError(
                "NameField is not assigned."
            );
        }

        if (pinField == null)
        {
            Debug.LogError(
                "PinField is not assigned."
            );
        }
    }


    // ==================================================
    // 会員登録
    // ==================================================
    public async void RegisterMember()
    {
        if (memberList == null ||
            memberList.Members == null)
        {
            Debug.LogError(
                "Member list is not available."
            );

            return;
        }

        if (nameField == null ||
            pinField == null)
        {
            Debug.LogError(
                "Member input fields are not assigned."
            );

            return;
        }

        string nickname =
            nameField.text.Trim();

        string pin =
            pinField.text.Trim();


        // ==================================================
        // Nickname確認
        // ==================================================
        if (string.IsNullOrEmpty(nickname))
        {
            Debug.LogWarning(
                "Please enter a nickname."
            );

            return;
        }

        if (nickname.Length > 8)
        {
            Debug.LogWarning(
                "Nickname must be 8 characters or fewer."
            );

            return;
        }


        // ==================================================
        // PIN確認
        // 会員PINは従来どおり4桁
        // ==================================================
        if (string.IsNullOrEmpty(pin))
        {
            Debug.LogWarning(
                "Please enter a PIN."
            );

            return;
        }

        if (pin.Length != 4)
        {
            Debug.LogWarning(
                "PIN must contain 4 digits."
            );

            return;
        }

        foreach (char c in pin)
        {
            if (!char.IsDigit(c))
            {
                Debug.LogWarning(
                    "PIN must contain only digits."
                );

                return;
            }
        }


        // ==================================================
        // 編集中のNickname重複確認
        //
        // 新規登録の場合は、ローカル一覧が古い可能性があるため
        // VPS側の重複チェックを正とする。
        // ==================================================
        if (!string.IsNullOrEmpty(editingMemberId))
        {
            foreach (MemberData member
                     in memberList.Members)
            {
                if (member.Nickname == nickname &&
                    member.MemberId != editingMemberId)
                {
                    Debug.LogWarning(
                        "This nickname is already registered: " +
                        nickname
                    );

                    return;
                }
            }
        }

        // ==================================================
        // 既存会員の編集保存
        // ==================================================
        if (!string.IsNullOrEmpty(editingMemberId))
        {
            MemberData editingMember =
                FindMemberById(editingMemberId);

            if (editingMember == null)
            {
                Debug.LogError("編集対象の会員が見つかりません。");
                return;
            }

            editingMember.Nickname = nickname;
            editingMember.Pin = pin;

            SaveMemberList();

            Debug.Log(
                "会員データを修正しました：" +
                editingMember.Nickname
            );

            editingMemberId = "";
            SceneManager.LoadScene("AdminList");
            return;
        }


        // ==================================================
        // 6文字Member ID発行
        //
        // M00001
        // M00002
        // ...
        // ==================================================
        if (registerButton != null)
        {
            registerButton.interactable = false;
        }

        BackendMember registeredMember;
        try
        {
            registeredMember = await BackendApiClient.RegisterAsync(
                nickname,
                pin);

            BackendLoginResponse login = await BackendApiClient.LoginAsync(
                registeredMember.nickname,
                pin);
            BackendSession.SetLogin(login);
        }
        catch (BackendApiException exception)
        {
            if (exception.StatusCode == 409)
            {
                Debug.LogWarning(
                    "This nickname is already registered on the server: " +
                    nickname);
            }
            else
            {
                Debug.LogError(
                    "会員登録サーバーへ接続できませんでした: " +
                    exception.Message);
            }

            if (registerButton != null)
            {
                registerButton.interactable = true;
            }
            return;
        }
        catch (System.Exception exception)
        {
            Debug.LogError(
                "会員登録サーバーへ接続できませんでした: " +
                exception.Message);
            if (registerButton != null)
            {
                registerButton.interactable = true;
            }
            return;
        }

        // 既存画面との互換性のため、サーバーの会員情報を
        // ローカル一覧にも反映する。
        MemberData newMember = new MemberData(
            registeredMember.memberId,
            registeredMember.nickname,
            pin);
        newMember.Rating = registeredMember.rating;
        newMember.Wins = registeredMember.wins;
        newMember.Losses = registeredMember.losses;
        newMember.Games = registeredMember.games;

        memberList.Members.Add(
            newMember
        );

        SaveMemberList();


        Debug.Log(
            "Member registered\n" +
            "------------------------------\n" +
            "Member ID: " +
            newMember.MemberId + "\n" +
            "Nickname: " +
            newMember.Nickname + "\n" +
            "Rating: " +
            newMember.Rating + "\n" +
            "League: " +
            newMember.League + "\n" +
            "Registration date: " +
            newMember.RegistrationDate + "\n" +
            "Last played date: " +
            newMember.LastPlayedDate + "\n" +
            "Wins: " +
            newMember.Wins + "\n" +
            "Losses: " +
            newMember.Losses + "\n" +
            "Games: " +
            newMember.Games + "\n" +
            "------------------------------\n" +
            "Current member count: " +
            memberList.Members.Count
        );


        nameField.text =
            string.Empty;

        pinField.text =
            string.Empty;

        SceneManager.LoadScene(
            MemberListSceneName
        );
    }

    // ==================================================
    // 編集モードの準備
    // ==================================================
    private void PrepareEditMode()
    {
        if (string.IsNullOrEmpty(editingMemberId))
        {
            return;
        }

        MemberData member = FindMemberById(editingMemberId);

        if (member == null)
        {
            Debug.LogError("編集対象の会員が見つかりません。");
            editingMemberId = "";
            return;
        }

        if (nameField != null)
        {
            nameField.text = member.Nickname;
        }

        if (pinField != null)
        {
            pinField.text = member.Pin;
        }

        if (registerButton != null)
        {
            TextMeshProUGUI label =
                registerButton.GetComponentInChildren<TextMeshProUGUI>();

            if (label != null)
            {
                label.text = "Save";
            }
        }
    }

    private MemberData FindMemberById(string memberId)
    {
        if (memberList == null || memberList.Members == null)
        {
            return null;
        }

        foreach (MemberData member in memberList.Members)
        {
            if (member != null && member.MemberId == memberId)
            {
                return member;
            }
        }

        return null;
    }


    // ==================================================
    // 次の6文字Member IDを作成
    // ==================================================
    private string CreateNextMemberId()
    {
        int largestNumber = 0;

        foreach (MemberData member
                 in memberList.Members)
        {
            if (member == null)
            {
                continue;
            }

            string id =
                member.MemberId;

            if (IsCurrentMemberId(id))
            {
                int number;

                if (int.TryParse(
                        id.Substring(1),
                        out number))
                {
                    if (number >
                        largestNumber)
                    {
                        largestNumber =
                            number;
                    }
                }
            }
        }

        int nextNumber =
            largestNumber + 1;

        if (nextNumber > 99999)
        {
            Debug.LogError(
                "Member IDの発行上限（M99999）に達しました。"
            );

            return string.Empty;
        }

        return
            "M" +
            nextNumber.ToString("D5");
    }


    // ==================================================
    // 旧形式と不正な既存Member IDを新形式へ直す
    // ==================================================
    private void NormalizeMemberIds()
    {
        if (memberList == null ||
            memberList.Members == null)
        {
            return;
        }

        bool changed = false;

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

            string normalizedMemberId =
                NormalizeMemberId(member.MemberId);

            if (!string.IsNullOrEmpty(normalizedMemberId) &&
                normalizedMemberId != member.MemberId)
            {
                member.MemberId = normalizedMemberId;
                changed = true;
            }
            else if (!IsSupportedMemberId(member.MemberId))
            {
                member.MemberId = CreateNextMemberId();

                if (string.IsNullOrEmpty(member.MemberId))
                {
                    continue;
                }

                changed = true;
            }
        }

        if (changed)
        {
            SaveMemberList();

            Debug.Log(
                "不正なMember IDをM + 5桁形式へ変換しました。"
            );
        }
    }


    // ==================================================
    // 現行形式（M + 数字5桁）か確認
    // ==================================================
    private bool IsCurrentMemberId(
        string memberId)
    {
        return IsMemberIdWithDigitCount(
            memberId,
            5
        );
    }


    // 現行形式と旧形式（M + 数字7桁）の両方を受け入れる
    private bool IsSupportedMemberId(
        string memberId)
    {
        return IsCurrentMemberId(memberId) ||
            IsMemberIdWithDigitCount(memberId, 7);
    }


    // M0000010 のような旧IDを M00010 へ変換する。
    // 5桁に収まらない旧IDは、互換性のためそのまま残す。
    private string NormalizeMemberId(
        string memberId)
    {
        if (IsCurrentMemberId(memberId))
        {
            return memberId;
        }

        if (!IsMemberIdWithDigitCount(memberId, 7))
        {
            return string.Empty;
        }

        int number;

        if (!int.TryParse(memberId.Substring(1), out number) ||
            number < 1 ||
            number > 99999)
        {
            return memberId;
        }

        return "M" + number.ToString("D5");
    }


    private bool IsMemberIdWithDigitCount(
        string memberId,
        int digitCount)
    {
        if (string.IsNullOrEmpty(
                memberId))
        {
            return false;
        }

        if (memberId.Length != digitCount + 1)
        {
            return false;
        }

        if (memberId[0] != 'M')
        {
            return false;
        }

        for (int i = 1;
             i < memberId.Length;
             i++)
        {
            if (!char.IsDigit(
                    memberId[i]))
            {
                return false;
            }
        }

        return true;
    }


    // ==================================================
    // 保存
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

        Debug.Log(
            "Member list saved. Member count: " +
            memberList.Members.Count
        );
    }


    // ==================================================
    // 読込み
    // ==================================================
    private void LoadMemberList()
    {
        if (PlayerPrefs.HasKey(SaveKey))
        {
            string json =
                PlayerPrefs.GetString(
                    SaveKey
                );

            memberList =
                JsonUtility.FromJson<
                    MemberListData
                >(json);

            if (memberList == null ||
                memberList.Members == null)
            {
                memberList =
                    new MemberListData();
            }

            // 旧バージョンが平文で保存したPINを端末から除去する。
            if (json.Contains("\"Pin\""))
            {
                SaveMemberList();
                Debug.Log("端末に残っていた旧形式のPIN情報を削除しました。");
            }

            Debug.Log(
                "Member list loaded. " +
                "Registered member count: " +
                memberList.Members.Count
            );
        }
        else
        {
            memberList =
                new MemberListData();

            Debug.Log(
                "No existing member list found. " +
                "A new member list was created."
            );
        }
    }
}
