public static class BackendSession
{
    public static string AccessToken { get; private set; }
    public static BackendMember Member { get; private set; }

    public static bool IsAuthenticated =>
        !string.IsNullOrEmpty(AccessToken) && Member != null;

    public static void SetLogin(BackendLoginResponse response)
    {
        AccessToken = response.accessToken;
        Member = response.member;
    }

    public static void UpdateMember(BackendMember member)
    {
        Member = member;
    }

    public static void Logout()
    {
        AccessToken = null;
        Member = null;
    }
}
