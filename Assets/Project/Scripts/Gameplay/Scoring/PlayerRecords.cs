using UnityEngine;

public static class PlayerRecords
{
    private const string FastestChaseKey = "Records.FastestChaseMs";
    private const string WinsKey = "Records.MatchWins";
    private const string LossesKey = "Records.MatchLosses";

    public static int FastestChaseMilliseconds => PlayerPrefs.GetInt(FastestChaseKey, -1);
    public static int MatchWins => Mathf.Max(0, PlayerPrefs.GetInt(WinsKey));
    public static int MatchLosses => Mathf.Max(0, PlayerPrefs.GetInt(LossesKey));

    public static void RecordChase(float seconds)
    {
        if (float.IsNaN(seconds) || float.IsInfinity(seconds) || seconds < 0f) return;

        int elapsed = Mathf.RoundToInt(seconds * 1000f);
        int fastest = FastestChaseMilliseconds;
        if (fastest >= 0 && elapsed >= fastest) return;

        PlayerPrefs.SetInt(FastestChaseKey, elapsed);
        PlayerPrefs.Save();
    }

    public static void RecordMatch(int playerScore, int opponentScore)
    {
        if (playerScore == opponentScore) return;

        bool won = playerScore > opponentScore;
        int total = won ? MatchWins : MatchLosses;
        if (total == int.MaxValue) return;

        PlayerPrefs.SetInt(won ? WinsKey : LossesKey, total + 1);
        PlayerPrefs.Save();
    }
}
