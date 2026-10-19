using MediatR;

namespace Application.Identity.Commands.Login;

public record LoginCommand(string Email, string Password) : IRequest<LoginResult>;
