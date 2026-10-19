namespace Application.Identity.Commands.ResetPassword;

public record ResetPasswordResult(bool Succeeded, string Message, IReadOnlyList<string> Errors)
{
    public static ResetPasswordResult Success(string message) => new(true, message, []);
    public static ResetPasswordResult Failure(string error) => new(false, string.Empty, [error]);
    public static ResetPasswordResult Failure(IEnumerable<string> errors) => new(false, string.Empty, errors.ToList());
}
