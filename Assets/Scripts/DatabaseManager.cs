using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Cysharp.Threading.Tasks;
using UnityEngine;

public class DatabaseManager : MonoBehaviour
{
    public static DatabaseManager Instance
    {
        get;
        private set;
    }

    private Record currentRecord;
    private List<RecordSummary> rsList;

    private UniTaskCompletionSource databaseOpenTcs;
    private UniTaskCompletionSource savedTcs;
    private UniTaskCompletionSource<Record> loadTcs;

    private UniTaskCompletionSource<List<RecordSummary>>
        loadListTcs;

    private bool isInitialized = false;
    private bool isSaving = false;

    // ==================================================
    // Unity Editor用ローカル保存
    // ==================================================
    private LocalRecordDatabase localDatabase;

    private string LocalDatabasePath
    {
        get
        {
            return Path.Combine(
                Application.persistentDataPath,
                "5ryujin_records.json"
            );
        }
    }

    // ==================================================
    // Awake
    // ==================================================
    private void Awake()
    {
        if (Instance != null &&
            Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;

        DontDestroyOnLoad(gameObject);
    }

#if UNITY_WEBGL && !UNITY_EDITOR

    [DllImport("__Internal")]
    private static extern void OpenDatabase();

    [DllImport("__Internal")]
    private static extern void SaveRecord(string json);

    [DllImport("__Internal")]
    private static extern void LoadRecord(string id);

    [DllImport("__Internal")]
    private static extern void LoadRecordList();

#endif

    // ==================================================
    // データベース初期化
    // ==================================================
    public async UniTask InitializeAsync()
    {
        if (isInitialized)
        {
            return;
        }

#if UNITY_WEBGL && !UNITY_EDITOR

        databaseOpenTcs =
            new UniTaskCompletionSource();

        OpenDatabase();

        await databaseOpenTcs.Task;

#else

        LoadLocalDatabase();

        await UniTask.CompletedTask;

#endif

        isInitialized = true;

        Debug.Log(
            "★ 棋譜データベースを初期化しました"
        );
    }

    // ==================================================
    // 棋譜保存
    // ==================================================
    public async UniTask SaveAsync(
        Record record)
    {
        if (record == null)
        {
            Debug.LogError(
                "★ 保存する棋譜がnullです"
            );
            return;
        }

        if (isSaving)
        {
            Debug.LogWarning(
                "★ 棋譜を保存中です"
            );
            return;
        }

        await InitializeAsync();

#if UNITY_WEBGL && !UNITY_EDITOR

        isSaving = true;

        savedTcs =
            new UniTaskCompletionSource();

        string json =
            JsonUtility.ToJson(record);

        SaveRecord(json);

        await savedTcs.Task;

        isSaving = false;

#else

        isSaving = true;

        SaveLocalRecord(record);

        await UniTask.CompletedTask;

        isSaving = false;

#endif

        Debug.Log(
            "★ 棋譜を保存しました : " +
            record.id
        );
    }

    // ==================================================
    // 棋譜1件読み込み
    // ==================================================
    public async UniTask<Record> LoadAsync(
        string id)
    {
        await InitializeAsync();

#if UNITY_WEBGL && !UNITY_EDITOR

        loadTcs =
            new UniTaskCompletionSource<Record>();

        LoadRecord(id);

        return await loadTcs.Task;

#else

        if (localDatabase == null ||
            localDatabase.records == null)
        {
            Debug.LogWarning(
                "★ ローカル棋譜がありません"
            );
            return null;
        }

        Record record =
            localDatabase.records.Find(
                item => item != null &&
                        item.id == id
            );

        currentRecord = record;

        await UniTask.CompletedTask;

        return record;

#endif
    }

    // ==================================================
    // 棋譜一覧読み込み
    // ==================================================
    public async UniTask<List<RecordSummary>>
        LoadRecordSummaryListAsync()
    {
        await InitializeAsync();

#if UNITY_WEBGL && !UNITY_EDITOR

        loadListTcs =
            new UniTaskCompletionSource<
                List<RecordSummary>
            >();

        LoadRecordList();

        return await loadListTcs.Task;

#else

        List<RecordSummary> summaries =
            new List<RecordSummary>();

        if (localDatabase != null &&
            localDatabase.records != null)
        {
            foreach (Record record
                     in localDatabase.records)
            {
                if (record == null)
                {
                    continue;
                }

                summaries.Add(
                    new RecordSummary
                    {
                        id = record.id,
                        name = record.name,
                        matchId = record.matchId
                    }
                );
            }
        }

        rsList = summaries;

        await UniTask.CompletedTask;

        Debug.Log(
            "★ 棋譜一覧を読み込みました : " +
            summaries.Count +
            "件"
        );

        return summaries;

#endif
    }

    // ==================================================
    // Unity Editor用：データベース読込
    // ==================================================
    private void LoadLocalDatabase()
    {
        try
        {
            if (!File.Exists(LocalDatabasePath))
            {
                localDatabase =
                    new LocalRecordDatabase
                    {
                        records =
                            new List<Record>()
                    };

                Debug.Log(
                    "★ 新しいローカル棋譜データベースを作成します"
                );

                return;
            }

            string json =
                File.ReadAllText(
                    LocalDatabasePath
                );

            if (string.IsNullOrWhiteSpace(json))
            {
                localDatabase =
                    new LocalRecordDatabase
                    {
                        records =
                            new List<Record>()
                    };

                return;
            }

            localDatabase =
                JsonUtility.FromJson<
                    LocalRecordDatabase
                >(json);

            if (localDatabase == null)
            {
                localDatabase =
                    new LocalRecordDatabase();
            }

            if (localDatabase.records == null)
            {
                localDatabase.records =
                    new List<Record>();
            }

            Debug.Log(
                "★ ローカル棋譜を読み込みました : " +
                localDatabase.records.Count +
                "件"
            );
        }
        catch (System.Exception exception)
        {
            Debug.LogError(
                "★ ローカル棋譜の読み込みに失敗 : " +
                exception.Message
            );

            localDatabase =
                new LocalRecordDatabase
                {
                    records =
                        new List<Record>()
                };
        }
    }

    // ==================================================
    // Unity Editor用：棋譜保存
    // ==================================================
    private void SaveLocalRecord(
        Record record)
    {
        try
        {
            if (localDatabase == null)
            {
                localDatabase =
                    new LocalRecordDatabase();
            }

            if (localDatabase.records == null)
            {
                localDatabase.records =
                    new List<Record>();
            }

            if (!string.IsNullOrEmpty(record.matchId) &&
                localDatabase.records.Exists(
                    item => item != null &&
                            item.matchId == record.matchId))
            {
                Debug.Log("This match record has already been saved.");
                return;
            }

            int existingIndex =
                localDatabase.records.FindIndex(
                    item => item != null &&
                            item.id == record.id
                );

            if (existingIndex >= 0)
            {
                localDatabase.records[
                    existingIndex
                ] = record;
            }
            else
            {
                localDatabase.records.Add(
                    record
                );
            }

            string json =
                JsonUtility.ToJson(
                    localDatabase,
                    true
                );

            File.WriteAllText(
                LocalDatabasePath,
                json
            );

            currentRecord = record;

            Debug.Log(
                "★ ローカル棋譜保存先 : " +
                LocalDatabasePath
            );
        }
        catch (System.Exception exception)
        {
            Debug.LogError(
                "★ ローカル棋譜の保存に失敗 : " +
                exception.Message
            );
        }
    }

    // ==================================================
    // Storage.jslibからのコールバック
    // ==================================================
    public void OnDatabaseOpened()
    {
        databaseOpenTcs?.TrySetResult();
    }

    public void OnDatabaseOpenFailed()
    {
        databaseOpenTcs?.TrySetException(
            new System.Exception(
                "Database open failed"
            )
        );
    }

    public void OnRecordSaved()
    {
        savedTcs?.TrySetResult();
    }

    public void OnRecordSaveFailed()
    {
        isSaving = false;

        savedTcs?.TrySetException(
            new System.Exception(
                "Record save failed"
            )
        );
    }

    public void OnRecordLoaded(
        string json)
    {
        try
        {
            Record record =
                JsonUtility.FromJson<Record>(
                    json
                );

            currentRecord = record;

            loadTcs?.TrySetResult(record);
        }
        catch (System.Exception exception)
        {
            loadTcs?.TrySetException(
                exception
            );
        }
    }

    public void OnRecordNotFound()
    {
        loadTcs?.TrySetException(
            new System.Exception(
                "Record not found"
            )
        );
    }

    public void OnRecordLoadFailed()
    {
        loadTcs?.TrySetException(
            new System.Exception(
                "Record load failed"
            )
        );
    }

    public void OnRecordListLoaded(
        string json)
    {
        try
        {
            RecordSummaryList wrapper =
                JsonUtility.FromJson<
                    RecordSummaryList
                >(json);

            if (wrapper == null ||
                wrapper.records == null)
            {
                rsList =
                    new List<RecordSummary>();
            }
            else
            {
                rsList = wrapper.records;
            }

            loadListTcs?.TrySetResult(
                rsList
            );
        }
        catch (System.Exception exception)
        {
            loadListTcs?.TrySetException(
                exception
            );
        }
    }

    public void OnRecordListLoadFailed()
    {
        loadListTcs?.TrySetException(
            new System.Exception(
                "Record list load failed"
            )
        );
    }

    // ==================================================
    // 取得用
    // ==================================================
    public string GetCurrentId()
    {
        return currentRecord?.id;
    }

    public string GetCurrentName()
    {
        return currentRecord?.name;
    }

    public List<MoveData> GetCurrentMdList()
    {
        if (currentRecord == null)
        {
            return null;
        }

        MoveDataList moveDataList =
            JsonUtility.FromJson<
                MoveDataList
            >(currentRecord.mdList);

        return moveDataList?.moves;
    }

    public List<RecordSummary>
        GetRecordList()
    {
        return rsList;
    }
}

// ==================================================
// Unity Editor用ローカル棋譜データベース
// ==================================================
[System.Serializable]
public class LocalRecordDatabase
{
    public List<Record> records =
        new List<Record>();
}

// ==================================================
// 棋譜一覧用
// ==================================================
[System.Serializable]
public class RecordSummary
{
    public string id;
    public string name;
    public string matchId;
}

[System.Serializable]
public class RecordSummaryList
{
    public List<RecordSummary> records;
}

// ==================================================
// 棋譜本体
// ==================================================
[System.Serializable]
public class Record
{
    public string id;
    public string name;
    public string matchId;
    public string mdList;
}

// ==================================================
// MoveDataリスト用ラッパー
// ==================================================
[System.Serializable]
public class MoveDataList
{
    public List<MoveData> moves;
}
