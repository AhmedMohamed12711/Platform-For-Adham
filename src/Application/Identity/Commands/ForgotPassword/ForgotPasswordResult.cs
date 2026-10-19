namespace Application.Identity.Commands.ForgotPassword;

public record ForgotPasswordResult(bool Succeeded, string Message, IReadOnlyList<string> Errors)
{
    public static ForgotPasswordResult Success(string message) => new(true, message, []);
    public static ForgotPasswordResult Failure(string error) => new(false, string.Empty, [error]);
}
