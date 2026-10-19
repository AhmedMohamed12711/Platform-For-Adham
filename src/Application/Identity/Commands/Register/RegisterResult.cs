namespace Application.Identity.Commands.Register;

public record RegisterResult(bool Succeeded, Guid? UserId, IReadOnlyList<string> Errors)
{
    public static RegisterResult Success(Guid userId) => new(true, userId, []);
    public static RegisterResult Failure(IEnumerable<string> errors) => new(false, null, errors.ToList());
}
