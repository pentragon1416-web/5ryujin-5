using System.Collections;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public class Board : MonoBehaviour
{
    [SerializeField] GameObject tile;
    [SerializeField] GameObject grid;
    [SerializeField] GameObject button;
    [SerializeField] GameObject canvas;
    [SerializeField] GameObject turnText;
    [SerializeField] TextMeshProUGUI tmp;
    [SerializeField] GameObject goHomeButton;
    private GameObject retryReportButton;

    public static bool turn { get; private set; } // false = 1P
    public static Board instance;

    [SerializeField] GameObject pc;

    // =========================
    // ★ Inspectorで対応付ける用
    // =========================
    [System.Serializable]
    public struct PieceImagePair
    {
        public PieceType type;
        public GameObject image;
    }

    [SerializeField]
    private List<PieceImagePair> images;

    private Dictionary<PieceType, GameObject> imageDict;
    private Dictionary<(bool, PieceType), Stock> stockDict;
    private bool isJudged = false;
    private string resultMessage = "";

    void Awake()
    {
        turn = false;
        instance = this;
        stockDict = new Dictionary<(bool, PieceType), Stock>();

        // Dictionary化
        imageDict = new Dictionary<PieceType, GameObject>();
        foreach (var pair in images)
        {
            imageDict[pair.type] = pair.image;
        }

        for (int i = 0; i < 30; i++)
        {
            for (int j = 0; j < 60; j++)
            {
                GameObject t = Instantiate(tile, transform);
                t.transform.position = new Vector3(j, i, 0);
            }
        }

        for (int i = 0; i < 11; i++)
        {
            GameObject t = Instantiate(grid, transform);
            t.transform.position = new Vector3(i * 5 + 4.5f, 14.5f, 0);
            t.transform.localScale = new Vector3(0.3f, 30, 1);
        }

        for (int i = 0; i < 5; i++)
        {
            GameObject t = Instantiate(grid, transform);
            t.transform.position = new Vector3(29.5f, i * 5 + 4.5f, 0);
            t.transform.localScale = new Vector3(60, 0.3f, 1);
        }

        GameObject firstPlayerIButton = null;

        // =========================
        // PieceTypeベース生成
        // =========================
        int pieceIndex = 0;

    List<PieceType> pieceTypes = new List<PieceType>
    {
        PieceType.F,
        PieceType.I,
        PieceType.L,
        PieceType.N,
        PieceType.T,
        PieceType.U,
        PieceType.V,
        PieceType.W,
        PieceType.X,
        PieceType.Y,
        PieceType.Z,
        PieceType.P
    };

        foreach (PieceType type in pieceTypes)
        {
            if (!imageDict.TryGetValue(type, out GameObject imagePrefab))
            {
                Debug.LogWarning("PieceType の画像が設定されていません: " + type);
                continue;
            }

            // 上側（2P）
            GameObject t = Instantiate(button, canvas.transform);
            var pb = t.GetComponent<PieceButton>();
            pb.pieceType = type;
            pb.turn = true;

            var st = t.GetComponent<Stock>();
            st.pieceType = type;
            st.isFirstPlayer = true;
            st.image = imagePrefab;

            st.GenerateButton(Color.white);

            // stockDictに追加
            stockDict[(true, type)] = st;

            t.transform.localPosition = new Vector3(pieceIndex * 150 - 825, 480, 0);

            // 下側（1P）
            t = Instantiate(button, canvas.transform);
            pb = t.GetComponent<PieceButton>();
            pb.pieceType = type;
            pb.turn = false;

            st = t.GetComponent<Stock>();
            st.pieceType = type;
            st.isFirstPlayer = false;
            st.image = imagePrefab;

            st.GenerateButton(Color.white);

            // stockDictに追加
            stockDict[(false, type)] = st;

            t.transform.localPosition = new Vector3(pieceIndex * 150 - 825, -480, 0);

            if (type == PieceType.F)
            {
                firstPlayerIButton = t;
            }
            

            pieceIndex++;
        }

        if (firstPlayerIButton != null)
        {
            firstPlayerIButton.transform.SetAsLastSibling();
        }
    }

    void Update()
    {
        if (Input.GetKeyDown(KeyCode.Space))
        {
            Change();
        }
    }
    public void SetPieceCursor(NetworkPieceCursor npc)
    {
        pc = npc.gameObject;
    }

    public void SetPieceCursor(GameObject cursorObject)
    {
        pc = cursorObject;
    }

    public void Change()
    {
        turn = !turn;

        if (turn)
        {
            turnText.transform.localPosition = new Vector3(0, -18, 10);
        }
        else
        {
            turnText.transform.localPosition = new Vector3(0, 18, 10);
        }

        Timer.ResetCounter();
    }

    public void ChangeTo(bool t)
    {
        turn = t;
        if (turn)
        {
            turnText.transform.localPosition = new Vector3(0, -18, 10);
        }
        else
        {
            turnText.transform.localPosition = new Vector3(0, 18, 10);
        }

        Timer.ResetCounter();
    }

    public void Judge()
    {
        Debug.Log("isJudged =" + isJudged);
        int r1 = MdMap.reach[false];
        int r2 = 29 - MdMap.reach[true];

        if (r1 == r2)
        {
            Win(2);
        }
        else if (r1 > r2)
        {
            Win(1);
        }
        else
        {
            Win(2);
        }
    }

    public void Win(int i)
    {
        if (isJudged) return;
        resultMessage = $"Player{i} win!!";
        tmp.text = resultMessage;
        tmp.transform.parent.gameObject.SetActive(true);
        if (pc != null)
        {
            pc.SetActive(false);
        }

        PieceCursor.instance?.SetCanOperate(false);

        goHomeButton.SetActive(true);
        isJudged = true;

        if (!GameRecord.IsLocalRecord())
        {
            BackendMatchReporter.ReportAsync(i).Forget();
        }
    }

    public void Giveup(int i)
    {
        if (i == 1)
        {
            Win(1);
        }

        if (i == 2)
        {
            Win(2);
        }
    }

    public void Restart()
    {
        SceneManager.LoadScene("HomeScene");
    }

    public void SetHomeButtonLabel(string label)
    {
        if (goHomeButton == null)
        {
            return;
        }

        TextMeshProUGUI labelText =
            goHomeButton.GetComponentInChildren<TextMeshProUGUI>(true);

        if (labelText != null)
        {
            labelText.text = label;
        }

        // Keep this control above the large matching-message UI.
        goHomeButton.transform.SetAsLastSibling();
    }

    public void ShowRetryReportButton()
    {
        EnsureRetryReportButton();
        retryReportButton?.SetActive(true);
        retryReportButton?.transform.SetAsLastSibling();

        if (tmp != null && !string.IsNullOrEmpty(resultMessage))
        {
            tmp.text = resultMessage +
                "\n結果を送信できませんでした。「再送」を押してください。";
        }
    }

    public void HideRetryReportButton()
    {
        if (retryReportButton != null)
        {
            retryReportButton.SetActive(false);
        }

        if (tmp != null && !string.IsNullOrEmpty(resultMessage))
        {
            tmp.text = resultMessage;
        }
    }

    private void EnsureRetryReportButton()
    {
        if (retryReportButton != null || goHomeButton == null)
        {
            return;
        }

        RectTransform homeRect = goHomeButton.GetComponent<RectTransform>();
        Transform parent = goHomeButton.transform.parent;
        retryReportButton = new GameObject(
            "RetryReportButton",
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(Image),
            typeof(Button));
        retryReportButton.transform.SetParent(parent, false);

        RectTransform retryRect =
            retryReportButton.GetComponent<RectTransform>();
        if (homeRect != null)
        {
            retryRect.anchorMin = homeRect.anchorMin;
            retryRect.anchorMax = homeRect.anchorMax;
            retryRect.pivot = homeRect.pivot;
            retryRect.sizeDelta = homeRect.sizeDelta;
            retryRect.anchoredPosition = homeRect.anchoredPosition +
                Vector2.left * (homeRect.rect.width + 20f);
        }

        Image retryImage = retryReportButton.GetComponent<Image>();
        Image homeImage = goHomeButton.GetComponent<Image>();
        if (homeImage != null)
        {
            retryImage.sprite = homeImage.sprite;
            retryImage.type = homeImage.type;
            retryImage.color = homeImage.color;
        }

        TextMeshProUGUI homeLabel =
            goHomeButton.GetComponentInChildren<TextMeshProUGUI>(true);
        if (homeLabel != null)
        {
            TextMeshProUGUI retryLabel = Instantiate(
                homeLabel,
                retryReportButton.transform);
            retryLabel.text = "再送";
            retryLabel.raycastTarget = false;
        }

        Button retryButton = retryReportButton.GetComponent<Button>();
        retryButton.onClick.AddListener(
            BackendMatchReporter.RetryLastReport);
        retryReportButton.SetActive(false);
    }

    public void DecrementStock(bool player, PieceType type)
    {
        if (stockDict.TryGetValue((player, type), out Stock stock))
        {
            stock.Decrement(); // Stock側にある想定
        }
        else
        {
            // Debug.LogError($"Stockが見つかりません: player={player}, type={type}");
        }
    }
    public void ResetStock()
    {
        foreach (var pair in stockDict)
        {
            pair.Value.Reset();
        }
        ChangeTo(false);
    }
}
