using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class Timer : MonoBehaviour
{
    public static int limit = 30;
    public static bool stop = false;

    [SerializeField] Image image;

    public static float counter = 0;
    public static int passCounter;

    [SerializeField] PieceCursor pc;
    [SerializeField] TextMeshProUGUI timelimit;

    void Start()
    {
        counter = 0;
        passCounter = 0;

        ApplyLimit();
    }

    void Update()
    {
        if (stop) return;

        // 制限時間表示を固定表示
        ApplyLimit();

        if (limit <= 0) return;

        // 白い円形タイマーは従来どおり減少させる
        if (image != null)
        {
            image.fillAmount = (limit - counter) / limit;
        }

        // 内部カウンターは従来どおり進める
        counter += Time.deltaTime;

        // 制限時間を超えたとき
        if (counter > limit)
        {
            counter = 0;

            if (CpuMatchController.Active != null)
            {
                CpuMatchController.Active.TryPass(Board.turn);
                return;
            }

            passCounter += 1;

            if (passCounter == 4)
            {
                if (Board.instance != null)
                {
                    Board.instance.Judge();
                }
            }

            if (pc != null)
            {
                pc.Trash();
            }

            if (Board.instance != null)
            {
                Board.instance.Change();
            }
            else
            {
                StopCounter();
            }
        }
    }

    // ==================================================
    // 制限時間表示
    // ==================================================
    void ApplyLimit()
    {
        // 記録再現中はタイマーを停止してANL表示
        if (GameRecord.GetMode() == RecordMode.Replay)
        {
            limit = 360000;
            StopCounter();

            if (image != null)
            {
                image.fillAmount = 1f;
            }

            if (timelimit != null)
            {
                timelimit.text = "ANL";
            }

            return;
        }

        if (timelimit == null)
        {
            return;
        }

        // 通常対戦ではlimitの設定値を固定表示
        ApplyText(limit);
    }
    
    // ==================================================
    // 固定表示
    // ==================================================
    void ApplyText(int limit)
    {
        if (timelimit == null) return;

        switch (limit)
        {
            case 30:
                timelimit.text = "30\nsec";
                break;

            case 60:
                timelimit.text = "1\nmin";
                break;

            case 180:
                timelimit.text = "3\nmin";
                break;

            case 360000:
                timelimit.text = "ANL";
                break;

            default:
                if (limit <= 0)
                {
                    timelimit.text = "ANL";
                }
                else if (limit < 60)
                {
                    timelimit.text = limit + "\nsec";
                }
                else
                {
                    timelimit.text = (limit / 60) + "\nmin";
                }
                break;
        }
    }

    // ==================================================
    // カウンター初期化
    // ==================================================
    public static void ResetCounter()
    {
        stop = false;

        if (counter != 0)
        {
            counter = 0;
            passCounter = 0;
        }
    }

    // ==================================================
    // カウンター停止
    // ==================================================
    public static void StopCounter()
    {
        stop = true;
    }

    // ==================================================
    // カウンター開始
    // ==================================================
    public static void StartCounter()
    {
        stop = false;
    }

    // ==================================================
    // PASS・時間切れ処理
    // ==================================================
    public void Skip(bool p)
    {
        if (p == Board.turn)
        {
            counter += limit;
        }
    }
}
