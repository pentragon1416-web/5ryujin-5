using UnityEngine;

public class SessionManager : MonoBehaviour
{
    public static SessionManager Instance;

    public RoomSettings Settings;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            // 前のSessionManagerが持つ設定を引き継ぐ
            Settings = Instance.Settings;

            Destroy(Instance.gameObject);
        }

        Instance = this;

        DontDestroyOnLoad(gameObject);

        if (string.IsNullOrEmpty(Settings.roomNumber))
        {
            Settings = new RoomSettings
            {
                roomNumber = "0",
                turnTime = 60,
                playerName = "",
                gameLevel = "STD",
                matchMode = MatchMode.Online,
                cpuDifficulty = CpuDifficulty.Normal,
                isPlayer2 = false,
                matchRole = MatchRole.Player1,
                backendMatchId = "",
                playerRating = RatingCalculator.InitialRating
            };
        }

        if (Settings.playerRating < RatingCalculator.MinimumRating)
        {
            Settings.playerRating = RatingCalculator.InitialRating;
        }
    }

    public void SetRoomSettings(RoomSettings roomSettings)
    {
        Settings = roomSettings;
    }

    public void SetRoomNumber(string roomNumber)
    {
        Settings.roomNumber = roomNumber;
    }

    public void SetSessionIdentity(string roomNumber, string backendMatchId)
    {
        Settings.roomNumber = roomNumber ?? "";
        Settings.backendMatchId = backendMatchId ?? "";
    }

    public void SetTurnTime(int turnTime)
    {
        Settings.turnTime = turnTime;
    }

    public void SetPlayerName(string playerName)
    {
        Settings.playerName = playerName;
    }

    public void SetGameLevel(string gameLevel)
    {
        Settings.gameLevel = gameLevel;
    }

    public void SetPlayerRole(bool isPlayer2)
    {
        SetMatchRole(isPlayer2 ? MatchRole.Player2 : MatchRole.Player1);
    }

    public void SetCpuMatch(CpuDifficulty difficulty)
    {
        bool humanIsPlayer2 = difficulty == CpuDifficulty.Hard;

        Settings.matchMode = MatchMode.Cpu;
        Settings.cpuDifficulty = difficulty;
        Settings.isPlayer2 = humanIsPlayer2;
        Settings.matchRole = humanIsPlayer2
            ? MatchRole.Player2
            : MatchRole.Player1;
        Settings.backendMatchId = "";
        Settings.roomNumber = "CPU";
    }

    public void SetOnlineMatch()
    {
        Settings.matchMode = MatchMode.Online;
    }

    public bool IsCpuMatch()
    {
        return Settings.matchMode == MatchMode.Cpu;
    }

    public void SetMatchRole(MatchRole role)
    {
        Settings.matchRole = role;
        Settings.isPlayer2 = role == MatchRole.Player2;
    }

    public MatchRole GetMatchRole()
    {
        return Settings.matchRole;
    }

    public string GetRoomNumber()
    {
        return Settings.roomNumber;
    }

    public string GetPlayerName()
    {
        return Settings.playerName;
    }

    public string GetGameLevel()
    {
        return Settings.gameLevel;
    }

    public bool IsPlayer2()
    {
        return Settings.isPlayer2;
    }

    public void SetBackendMatch(string matchId)
    {
        Settings.backendMatchId = matchId;
    }

    public void SetPlayerRating(int rating)
    {
        Settings.playerRating = rating;
    }
}

[System.Serializable]
public struct RoomSettings
{
    public string roomNumber;
    public int turnTime;

    // 対戦登録情報
    public string playerName;
    public string gameLevel;
    public MatchMode matchMode;
    public CpuDifficulty cpuDifficulty;

    // true：先に待機するPlayer2
    // false：後から参加するPlayer1
    public bool isPlayer2;
    public MatchRole matchRole;
    public string backendMatchId;
    public int playerRating;
}

public enum MatchMode
{
    Online = 0,
    Cpu = 1
}

public enum CpuDifficulty
{
    Easy = 0,
    Normal = 1,
    Hard = 2
}

public enum MatchRole
{
    None = 0,
    Player1 = 1,
    Player2 = 2,
    Spectator = 3
}
