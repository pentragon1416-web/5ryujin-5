using System;
using System.Collections.Generic;

[Serializable]
public class MemberListData
{
    // 会員名簿
    public List<MemberData> Members;

    // ==================================================
    // コンストラクタ
    // ==================================================
    public MemberListData()
    {
        Members = new List<MemberData>();
    }
}
