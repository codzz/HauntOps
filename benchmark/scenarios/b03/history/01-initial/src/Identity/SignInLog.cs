namespace Identity;

public sealed record SignInAttempt(string User, bool Succeeded);

public static class SignInLog
{
    public static string Describe(SignInAttempt attempt) =>
        $"Sign-in for {attempt.User}: {(attempt.Succeeded ? "ok" : "rejected")}";
}
