namespace Goryujin.Api.Domain;

public static class LeagueCalculator
{
    public static string Calculate(int rating)
    {
        return rating switch
        {
            >= 1200 => "黄竜",
            >= 1150 => "白竜",
            >= 1100 => "青竜",
            >= 1050 => "黒竜",
            _ => "赤竜"
        };
    }
}
