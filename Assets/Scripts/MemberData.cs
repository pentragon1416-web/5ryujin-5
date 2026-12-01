using System;

[Serializable]
public class MemberData
{
    // 1. 会員ID
    public string MemberId;

    // 2. ニックネーム
    public string Nickname;

    // 3. 暗証番号
    // PINはVPSだけで安全に管理し、端末のPlayerPrefsには保存しない。
    [NonSerialized]
    public string Pin;

    // 4. レーティング
    public int Rating;

    // 5. 所属リーグ
    public string League;

    // 6. 登録日
    public string RegistrationDate;

    // 7. 最終対戦日
    public string LastPlayedDate;

    // 8. 勝数
    public int Wins;

    // 9. 敗数
    public int Losses;

    // 10. 対戦数
    public int Games;


    // ==================================================
    // 新規会員作成用
    // ==================================================
    public MemberData(
        string memberId,
        string nickname,
        string pin)
    {
        MemberId = memberId;
        Nickname = nickname;
        Pin = pin;

        // 初期レーティング
        Rating = RatingCalculator.InitialRating;

        // 初期所属リーグ
        League = "赤竜";

        // 登録日
        RegistrationDate = DateTime.Now.ToString("yyyy-MM-dd");

        // まだ対戦していないので空欄
        LastPlayedDate = "";

        // 初期戦績
        Wins = 0;
        Losses = 0;
        Games = 0;
    }
}
