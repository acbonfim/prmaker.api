using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using AutoMapper;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using ProAuth.Services.Contracts;
using cliqx.auth.api.Dtos;
using cliqx.auth.api.Models.Identity;
using cliqx.auth.api.Security;
using ProSales.Repository.Contexts;
using cliqx.auth.api.Services;
using cliqx.auth.api.Models.Types;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;
using LoginEvent = cliqx.auth.api.Models.LoginEvent;

namespace ProAuth.Services.Application;

public class UserService : IUserService
{
    public UserManager<User> _userManager { get; }
    public SignInManager<User> _signInManager { get; }
    public RoleManager<Role> _roleInManager { get; }
    public IMapper _mapper { get; }
    public readonly DefaultContext context;
    private readonly IPasswordService _passService;
    private readonly IHttpContextAccessor _http;
    private readonly ILogger<UserService> _logger;
    private readonly cliqx.auth.api.Services.Application.AccessKeyService _keys;

    public UserService(UserManager<User> UserManager
    , SignInManager<User> signInManager
    , RoleManager<Role> roleInManager
    , IMapper mapper
    , DefaultContext context,
IPasswordService passService,
    IHttpContextAccessor http,
    ILogger<UserService> logger,
    cliqx.auth.api.Services.Application.AccessKeyService keys)
    {
        _keys = keys;
        _http = http;
        _logger = logger;
        _userManager = UserManager;
        _signInManager = signInManager;
        _roleInManager = roleInManager;
        _mapper = mapper;
        this.context = context;
        _passService = passService;
    }
    public async Task<RetornoDto> RegisterUser(UserDto userDto)
    {
        var retorno = new RetornoDto();

        try
        {
            var user = _mapper.Map<User>(userDto);

            var userFound = await _userManager.FindByNameAsync(user.UserName);

            if (userFound != null)
            {
                retorno.Message = "Usuário já cadastrado!";
                retorno.StatusCode = StatusCodes.Status409Conflict;
                retorno.Object = userFound;
                return retorno;
            }

            var role = await _roleInManager.FindByNameAsync(userDto.Role);

            if (role == null)
            {
                retorno.Message = "Role não encontrada";
                retorno.StatusCode = StatusCodes.Status404NotFound;
                return retorno;
            }

            user.FullName = user.FullName.Trim();
            user.UserName = user.UserName.Trim();

            var result = await _userManager.CreateAsync(user, userDto.Password);


            if (role != null) await _userManager.AddToRoleAsync(user, userDto.Role);

            if (result.Succeeded)
            {
                await _passService.GenerateForgetCodeForUserName(user.UserName, TypeCodeEnum.RegisterNewUser);
                retorno.Success = true;
                retorno.Message = "Usuário criado com sucesso!";
                retorno.Object = await _userManager.FindByNameAsync(user.UserName);
            }
            else
            {
                retorno.Object = result.Errors;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine(ex.StackTrace);
            retorno.Success = false;
            retorno.Message = "Erro ao tentar adicionar usuário";
            retorno.Object = ex.Message;
        }

        return retorno;
    }

    public async Task<RetornoDto> GenerateApiKey(string username)
    {
        var retorno = new RetornoDto();

        var userFound = await _userManager.Users
            .FirstOrDefaultAsync(u => u.NormalizedUserName == username.ToUpper());

        if (userFound is null)
        {
            retorno.Message = "Usuario não encontrado";
            retorno.StatusCode = StatusCodes.Status404NotFound;
            return retorno;
        }

        if (userFound.Active == false)
        {
            retorno.Message = "Usuario desativado";
            retorno.StatusCode = StatusCodes.Status403Forbidden;
            return retorno;
        }

        var passwordOptions = _userManager.Options.SignIn;

        if (passwordOptions.RequireConfirmedEmail)
        {
            if (!userFound.EmailConfirmed)
            {
                retorno.Message = "E-mail não confirmado!";
                retorno.StatusCode = StatusCodes.Status403Forbidden;
                return retorno;
            }
        }

        var roles = await _userManager.GetRolesAsync(userFound);
        var services = await this.context.UserServices
            .Include(x => x.Service)
            .Select(x => new {x.Service.Name,x.Service.Description, x.UserId, x.Service.ExternalId})
                .Where(x => x.UserId == userFound.Id).ToListAsync();

        var userToReturn = _mapper.Map<UserDto>(userFound);

        // 0130: não existe mais api-key eterna — esta rota devolve a chave da sessão (validade curta, registrada).
        var session = await IssueSessionKeyAsync(userFound);

        var retornoToken = new
        {
            apiKey = session.Token,
            apiKeyExpiresAt = session.ExpiresAt,
            user = userToReturn,
            roles = roles,
            services = services,
        };

        

        retorno.Success = true;
        retorno.Message = "Api Key gerada com sucesso";
        retorno.StatusCode = StatusCodes.Status200OK;
        retorno.Object = retornoToken;


        return retorno;
    }

    /// <summary>Chave da sessão (0130), com o IP e o navegador de quem entrou.</summary>
    private Task<(string Token, DateTimeOffset ExpiresAt)> IssueSessionKeyAsync(User user) =>
        _keys.IssueSessionAsync(user, ClientIp(_http.HttpContext), _http.HttpContext?.Request.Headers.UserAgent.ToString());

    public async Task<RetornoDto> LoginUser(UserLoginDto userLogin)
    {
        User? attempted = null;
        var retorno = await LoginUserCore(userLogin, u => attempted = u);
        await RecordLoginAsync(userLogin?.UserName, attempted, retorno);
        return retorno;
    }

    /// <summary>
    /// Login por passkey (0125): a assinatura já foi conferida pelo <c>PasskeyService</c>; aqui valem as mesmas regras e
    /// a mesma resposta do login com senha (ativo, e-mail confirmado, tokens, último login, evento de uso).
    /// </summary>
    public async Task<RetornoDto> LoginWithPasskey(User user, string passkeyId)
    {
        RetornoDto retorno;
        try
        {
            retorno = CheckCanLogin(user) ?? await IssueLoginAsync(user);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erro no login por passkey de {UserName}", user.UserName);
            retorno = new RetornoDto
            {
                Message = "Erro ao tentar realizar login",
                StatusCode = StatusCodes.Status500InternalServerError
            };
        }
        await RecordLoginAsync(user.UserName, user, retorno, LoginEvent.MethodPasskey, passkeyId);
        return retorno;
    }

    /// <summary>Passkey recusada (0125) — entra no histórico de logins como falha.</summary>
    public Task RecordPasskeyFailure(User? user, string? passkeyId) =>
        RecordLoginAsync(user?.UserName, user, new RetornoDto { Success = false }, LoginEvent.MethodPasskey, passkeyId,
            LoginEvent.ReasonPasskeyFailed);

    /// <summary>
    /// Grava a tentativa de login (0079) — sucesso ou motivo da falha, IP e navegador. Aguardado dentro da requisição
    /// (Cloud Run estrangula a CPU depois da resposta); falha ao gravar só vira aviso no log.
    /// </summary>
    private async Task RecordLoginAsync(string? typedUserName, User? user, RetornoDto retorno,
        string method = LoginEvent.MethodPassword, string? passkeyId = null, string? forcedReason = null)
    {
        try
        {
            var request = _http.HttpContext?.Request;
            var reason = forcedReason ?? (retorno.Success ? LoginEvent.ReasonOk : retorno.StatusCode switch
            {
                StatusCodes.Status404NotFound => LoginEvent.ReasonNotFound,
                StatusCodes.Status401Unauthorized => LoginEvent.ReasonWrongPassword,
                StatusCodes.Status403Forbidden => user is { Active: false } ? LoginEvent.ReasonInactive : LoginEvent.ReasonUnconfirmed,
                _ => LoginEvent.ReasonError
            });
            context.LoginEvents.Add(new LoginEvent
            {
                At = DateTime.Now,
                UserId = user?.Id,
                UserExternalId = user?.ExternalId,
                UserName = LoginEvent.Cut(user?.UserName ?? typedUserName, LoginEvent.MaxUserNameLength) ?? "",
                Success = retorno.Success,
                Reason = reason,
                Ip = LoginEvent.Cut(ClientIp(_http.HttpContext), LoginEvent.MaxIpLength),
                UserAgent = LoginEvent.Cut(request?.Headers.UserAgent.ToString(), LoginEvent.MaxUserAgentLength),
                Method = method,
                PasskeyId = LoginEvent.Cut(passkeyId, LoginEvent.MaxPasskeyIdLength)
            });
            await context.SaveChangesAsync();
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Não registrei a tentativa de login de {UserName}", typedUserName);
        }
    }

    /// <summary>
    /// IP do cliente: o último salto do X-Forwarded-For (o que o proxy do Cloud Run acrescentou — os anteriores vêm do
    /// próprio cliente e podem ser forjados) ou o endereço da conexão.
    /// </summary>
    public static string? ClientIp(HttpContext? http)
    {
        if (http is null) return null;
        var forwarded = http.Request.Headers["X-Forwarded-For"].ToString();
        if (!string.IsNullOrWhiteSpace(forwarded))
        {
            var last = forwarded.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
            if (!string.IsNullOrEmpty(last)) return last;
        }
        var remote = http.Connection.RemoteIpAddress;
        return remote is null ? null : (remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote).ToString();
    }

    /// <summary>Regras que barram qualquer login (senha ou passkey): desativado, e-mail não confirmado. Null = pode entrar.</summary>
    private RetornoDto? CheckCanLogin(User userFound)
    {
        if (userFound.Active == false)
        {
            return new RetornoDto { Message = "Usuario desativado", StatusCode = StatusCodes.Status403Forbidden };
        }

        if (_userManager.Options.SignIn.RequireConfirmedEmail && !userFound.EmailConfirmed)
        {
            return new RetornoDto { Message = "E-mail não confirmado!", StatusCode = StatusCodes.Status403Forbidden };
        }

        return null;
    }

    /// <summary>Resposta do login com sucesso (tokens + usuário + papéis), igual para senha e passkey.</summary>
    private async Task<RetornoDto> IssueLoginAsync(User userFound)
    {
        var userToReturn = _mapper.Map<UserDto>(userFound);
        var roles = await _userManager.GetRolesAsync(userFound);

        userFound.DataUltimoLogin = DateTime.Now;

        await _userManager.UpdateAsync(userFound);

        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, userFound.Id.ToString()),
            new Claim(ClaimTypes.Name, userFound.UserName),
            new Claim("ExternalId", userFound.ExternalId.ToString())
        };

        foreach (var role in roles)
        {
            claims.Add(new Claim(ClaimTypes.Role, role));
        }

        // 0130: a chave da API principal (sessão) já vem no login — a tela não precisa pedir outra.
        var session = await IssueSessionKeyAsync(userFound);

        return new RetornoDto
        {
            Success = true,
            Message = "Login realizado com sucesso",
            StatusCode = StatusCodes.Status200OK,
            Object = new
            {
                accessToken = TokenService.GenerateAccessToken(claims),
                refreshToken = TokenService.GenerateRefreshToken(claims),
                apiKey = session.Token,
                apiKeyExpiresAt = session.ExpiresAt,
                user = userToReturn,
                roles = roles
            }
        };
    }

    private async Task<RetornoDto> LoginUserCore(UserLoginDto userLogin, Action<User?> found)
    {
        var retorno = new RetornoDto();

        try
        {
            var userFound = await _userManager.Users
                .FirstOrDefaultAsync(u => u.NormalizedUserName == userLogin.UserName.ToUpper());
            found(userFound);

            if (userFound == null)
            {
                retorno.Message = "Usuario não encontrado";
                retorno.StatusCode = StatusCodes.Status404NotFound;
                return retorno;
            }

            var blocked = CheckCanLogin(userFound);
            if (blocked is not null) return blocked;

            var passWordOk = await _userManager.CheckPasswordAsync(userFound, userLogin.Password);

            if (passWordOk)
            {
                retorno = await IssueLoginAsync(userFound);
            }
            else
            {
                retorno.Success = false;
                retorno.Message = "Senha incorreta";
                retorno.StatusCode = StatusCodes.Status401Unauthorized;
            }
        }
        catch (System.Exception ex)
        {
            Console.WriteLine(ex.StackTrace);
            retorno.Success = false;
            retorno.Message = "Erro ao tentar realizar login";
            retorno.StatusCode = StatusCodes.Status500InternalServerError;
            retorno.Object = ex.Message;
        }


        return retorno;
    }

    public async Task<RetornoDto> RefreshToken(TokenDto tokenDto)
    {
        var retorno = new RetornoDto();

        retorno.StatusCode = StatusCodes.Status404NotFound;
        retorno.Success = false;

        if (tokenDto is null)
        {
            retorno.Message = "Token null";
            return retorno;
        }

        string accessToken = tokenDto.AccessToken;
        string refreshToken = tokenDto.RefreshToken;


        try
        {
            var principal = await TokenService.GetPrincipalFromExpiredToken(refreshToken);

            var username = principal.Identity.Name;

            var userFound = await _userManager.Users
                .FirstOrDefaultAsync(u => u.NormalizedUserName == username.ToUpper());

            if (userFound == null)
            {
                retorno.Message = "Usuario não encontrado";
                retorno.StatusCode = StatusCodes.Status404NotFound;
                return retorno;
            }

            if (userFound.Active == false)
            {
                retorno.Message = "Usuario desativado";
                retorno.StatusCode = StatusCodes.Status403Forbidden;
                return retorno;
            }

            var newAccessToken = TokenService.GenerateAccessToken(principal.Claims);
            var newRefreshToken = TokenService.GenerateRefreshToken(principal.Claims);
            // 0130: cada refresh traz uma chave de sessão nova; a que o navegador mandou vence em 5 min.
            var session = await IssueSessionKeyAsync(userFound);
            await _keys.ShortenReplacedSessionAsync(tokenDto.ApiKey, userFound.Id);


            var newToken = new TokenDto()
            {
                AccessToken = newAccessToken,
                RefreshToken = newRefreshToken,
                ApiKey = session.Token,
                ApiKeyExpiresAt = session.ExpiresAt
            };

            retorno.Success = true;
            retorno.StatusCode = 200;
            retorno.Object = newToken;
            retorno.Message = "Access token gerado com sucesso";


        }
        catch (SecurityTokenException ex)
        {
            Console.WriteLine(ex.StackTrace);
            retorno.StatusCode = StatusCodes.Status403Forbidden;
            retorno.Success = false;
            retorno.Message = "Erro ao tentar realizar atualizar o token. Token invalido";
            retorno.Object = ex.Message;
        }
        catch (System.Exception ex)
        {
            Console.WriteLine(ex.StackTrace);
            retorno.StatusCode = StatusCodes.Status500InternalServerError;
            retorno.Success = false;
            retorno.Message = "Erro ao tentar realizar atualizar o token";
            retorno.Object = ex.Message;
        }


        return retorno;
    }

    public async Task<RetornoDto> ConfirmEmail(string userName, string code)
    {
        var retorno = new RetornoDto();

        try
        {

            var userFound = await _userManager.Users
                .FirstOrDefaultAsync(u => u.UserName.ToLower() == userName.ToLower());

            if (userFound == null)
            {
                retorno.Message = "Usuario não encontrado";
                retorno.StatusCode = StatusCodes.Status404NotFound;
                return retorno;
            }

            if (userFound.Active == false)
            {
                retorno.Message = "Usuario desativado";
                retorno.StatusCode = StatusCodes.Status403Forbidden;
                return retorno;
            }

            var codeFound = await this.context.UserForgetCodes.AsNoTracking().AsQueryable()
                .Where(x => x.UserId == userFound.Id && x.ForgetCode == code).FirstOrDefaultAsync();

            if (codeFound == null)
            {
                retorno.Message = "Codigo não encontrado";
                retorno.StatusCode = StatusCodes.Status404NotFound;
                return retorno;
            }

            if (DateTime.Now > codeFound.ExpirationDate)
            {
                retorno.Message = "Codigo expirado";
                retorno.StatusCode = StatusCodes.Status403Forbidden;
                return retorno;
            }



            userFound.EmailConfirmed = true;

            var appUser = await _userManager.UpdateAsync(userFound);

            if (!appUser.Succeeded)
            {
                retorno.StatusCode = StatusCodes.Status500InternalServerError;
                retorno.Success = true;
                retorno.Object = appUser.Errors;

                return retorno;
            }

            retorno.StatusCode = StatusCodes.Status200OK;
            retorno.Message = "E-mail confirmado com sucesso";
            retorno.Success = true;
            retorno.Object = _mapper.Map<UserDto>(userFound);

            return retorno;
        }
        catch (System.Exception e)
        {
            retorno.Object = e.Message;
            return retorno;
        }
    }

    public async Task<RetornoDto> GetAllUsers(int page, int itemsPerPage, string? search = null)
    {
        var retorno = new RetornoDto();
        try
        {
            var query = _userManager.Users
                .Include(u => u.UserRoles)
                    .ThenInclude(ur => ur.Role)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim().ToLower();
                query = query.Where(u =>
                    (u.FullName != null && u.FullName.ToLower().Contains(term))
                    || (u.UserName != null && u.UserName.ToLower().Contains(term))
                    || (u.Email != null && u.Email.ToLower().Contains(term)));
            }

            var count = await query.CountAsync();
            var totalPages = (int)Math.Ceiling((double)count / itemsPerPage);

            var users = await query
                .OrderBy(u => u.FullName)
                .Skip(page * itemsPerPage)
                .Take(itemsPerPage)
                .ToListAsync();

            // 0125: quantas passkeys cada um tem (o admin remove todas quando o aparelho some).
            var pageIds = users.Select(u => u.Id).ToList();
            var passkeyCounts = await context.UserPasskeys
                .Where(p => pageIds.Contains(p.UserId))
                .GroupBy(p => p.UserId)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count);

            var elements = users.Select(u => new UserListItemDto
            {
                Id = u.Id,
                UserName = u.UserName,
                Email = u.Email,
                FullName = u.FullName,
                Departamento = u.Departamento,
                Active = u.Active,
                ExternalId = u.ExternalId,
                CompanyId = u.CompanyId,
                ChannelOrigin = u.ChannelOrigin,
                ImagemUrlUser = u.ImagemUrlUser,
                LastLoginAt = u.DataUltimoLogin <= DateTime.MinValue.AddDays(1) ? null : u.DataUltimoLogin,
                Passkeys = passkeyCounts.GetValueOrDefault(u.Id),
                UserRoles = (u.UserRoles ?? new List<UserRole>())
                    .Where(ur => ur.Role != null)
                    .Select(ur => new UserRoleItemDto
                    {
                        Role = new RoleItemDto { Id = ur.Role.Id, Name = ur.Role.Name }
                    }).ToList()
            }).ToList();

            retorno.Object = new PagedResultDto<UserListItemDto>
            {
                Elements = elements,
                Page = page,
                ItemsPerPage = itemsPerPage,
                Total = count,
                TotalPages = totalPages,
                StillFetchable = (page + 1) * itemsPerPage < count
            };
            retorno.StatusCode = StatusCodes.Status200OK;
            retorno.Success = true;
            return retorno;
        }
        catch (System.Exception e)
        {
            retorno.Message = e.Message;
            retorno.StatusCode = StatusCodes.Status500InternalServerError;
            return retorno;
        }
    }

    public async Task<RetornoDto> ActiveToggle(int userId, bool isActive)
    {
        var retorno = new RetornoDto();
        try
        {
            var userFound = await _userManager.Users.FirstOrDefaultAsync(u => u.Id == userId);

            if (userFound is null)
            {
                retorno.Message = "Usuario não encontrado";
                retorno.StatusCode = StatusCodes.Status404NotFound;
                return retorno;
            }

            userFound.Active = isActive;

            var result = await _userManager.UpdateAsync(userFound);

            if (!result.Succeeded)
            {
                retorno.Message = "Erro ao atualizar status do usuário";
                retorno.StatusCode = StatusCodes.Status500InternalServerError;
                retorno.Object = result.Errors;
                return retorno;
            }

            retorno.Success = true;
            retorno.StatusCode = StatusCodes.Status200OK;
            retorno.Message = isActive ? "Usuário ativado" : "Usuário desativado";
            retorno.Object = new { id = userFound.Id, active = userFound.Active };
            return retorno;
        }
        catch (System.Exception e)
        {
            retorno.Message = e.Message;
            retorno.StatusCode = StatusCodes.Status500InternalServerError;
            return retorno;
        }
    }

    /// <summary>
    /// O Identity grava o usuário com um token de concorrência (<c>ConcurrencyStamp</c>): duas requisições que carregam o mesmo
    /// usuário e gravam quase juntas fazem a segunda falhar com <c>ConcurrencyFailure</c> ("Optimistic concurrency failure").
    /// É o que acontecia ao salvar o perfil e os cargos ao mesmo tempo. Quem perde a corrida relê o usuário e tenta de novo.
    /// </summary>
    private const int MaxConcurrencyAttempts = 4;

    private static bool IsConcurrencyFailure(IdentityResult result) =>
        result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure));

    /// <summary>Descarta o que o contexto rastreava (o usuário velho) e espera um pouco, com variação, antes de reler.</summary>
    private async Task BackOffAsync(int attempt)
    {
        context.ChangeTracker.Clear();
        await Task.Delay(Random.Shared.Next(30, 120) * attempt);
    }

    public async Task<RetornoDto> UpdateUser(UpdateUserDto userDto)
    {
        var retorno = new RetornoDto();
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                var userFound = await _userManager.Users.FirstOrDefaultAsync(u => u.Id == userDto.Id);

                if (userFound is null)
                {
                    retorno.Message = "Usuario não encontrado";
                    retorno.StatusCode = StatusCodes.Status404NotFound;
                    return retorno;
                }

                if (!string.IsNullOrWhiteSpace(userDto.FullName))
                    userFound.FullName = userDto.FullName.Trim();

                if (!string.IsNullOrWhiteSpace(userDto.Departamento))
                    userFound.Departamento = userDto.Departamento.Trim();

                if (!string.IsNullOrWhiteSpace(userDto.Email))
                {
                    userFound.Email = userDto.Email.Trim();
                    userFound.NormalizedEmail = userDto.Email.Trim().ToUpper();
                }

                var result = await _userManager.UpdateAsync(userFound);

                if (!result.Succeeded)
                {
                    if (IsConcurrencyFailure(result) && attempt < MaxConcurrencyAttempts)
                    {
                        await BackOffAsync(attempt);
                        continue;
                    }

                    retorno.Message = "Erro ao atualizar usuário";
                    retorno.StatusCode = StatusCodes.Status500InternalServerError;
                    retorno.Object = result.Errors;
                    return retorno;
                }

                retorno.Success = true;
                retorno.StatusCode = StatusCodes.Status200OK;
                retorno.Message = "Usuário atualizado com sucesso";
                retorno.Object = _mapper.Map<UserDto>(userFound);
                return retorno;
            }
        }
        catch (System.Exception e)
        {
            retorno.Message = e.Message;
            retorno.StatusCode = StatusCodes.Status500InternalServerError;
            return retorno;
        }
    }

    public async Task<RetornoDto> UpdateUserRoles(int userId, List<string> roles)
    {
        var retorno = new RetornoDto();
        try
        {
            var desired = (roles ?? new List<string>())
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Select(r => r.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            for (var attempt = 1; ; attempt++)
            {
                var userFound = await _userManager.Users.FirstOrDefaultAsync(u => u.Id == userId);

                if (userFound is null)
                {
                    retorno.Message = "Usuario não encontrado";
                    retorno.StatusCode = StatusCodes.Status404NotFound;
                    return retorno;
                }

                // Garante que todos os cargos solicitados existem antes de alterar nada.
                foreach (var role in desired)
                {
                    if (!await _roleInManager.RoleExistsAsync(role))
                    {
                        retorno.Message = $"Cargo '{role}' não encontrado";
                        retorno.StatusCode = StatusCodes.Status404NotFound;
                        return retorno;
                    }
                }

                var currentRoles = await _userManager.GetRolesAsync(userFound);

                var toAdd = desired
                    .Where(r => !currentRoles.Contains(r, StringComparer.OrdinalIgnoreCase))
                    .ToList();
                var toRemove = currentRoles
                    .Where(r => !desired.Contains(r, StringComparer.OrdinalIgnoreCase))
                    .ToList();

                if (toRemove.Any())
                {
                    var removeResult = await _userManager.RemoveFromRolesAsync(userFound, toRemove);
                    if (!removeResult.Succeeded)
                    {
                        // Outra requisição gravou o mesmo usuário no meio (ex.: o perfil, salvo junto com os cargos): relê e refaz.
                        if (IsConcurrencyFailure(removeResult) && attempt < MaxConcurrencyAttempts)
                        {
                            await BackOffAsync(attempt);
                            continue;
                        }

                        retorno.Message = "Erro ao remover cargos";
                        retorno.StatusCode = StatusCodes.Status500InternalServerError;
                        retorno.Object = removeResult.Errors;
                        return retorno;
                    }
                }

                if (toAdd.Any())
                {
                    var addResult = await _userManager.AddToRolesAsync(userFound, toAdd);
                    if (!addResult.Succeeded)
                    {
                        if (IsConcurrencyFailure(addResult) && attempt < MaxConcurrencyAttempts)
                        {
                            await BackOffAsync(attempt);
                            continue;
                        }

                        retorno.Message = "Erro ao adicionar cargos";
                        retorno.StatusCode = StatusCodes.Status500InternalServerError;
                        retorno.Object = addResult.Errors;
                        return retorno;
                    }
                }

                var updatedRoles = await _userManager.GetRolesAsync(userFound);

                retorno.Success = true;
                retorno.StatusCode = StatusCodes.Status200OK;
                retorno.Message = "Cargos atualizados com sucesso";
                retorno.Object = updatedRoles;
                return retorno;
            }
        }
        catch (System.Exception e)
        {
            retorno.Message = e.Message;
            retorno.StatusCode = StatusCodes.Status500InternalServerError;
            return retorno;
        }
    }

    public async Task<RetornoDto> ChangePassword(string username, string currentPassword, string newPassword)
    {
        var retorno = new RetornoDto();
        try
        {
            var userFound = await _userManager.Users
                .FirstOrDefaultAsync(u => u.NormalizedUserName == username.ToUpper());

            if (userFound is null)
            {
                retorno.Message = "Usuario não encontrado";
                retorno.StatusCode = StatusCodes.Status404NotFound;
                return retorno;
            }

            if (string.IsNullOrWhiteSpace(newPassword))
            {
                retorno.Message = "Nova senha não preenchida";
                retorno.StatusCode = StatusCodes.Status400BadRequest;
                return retorno;
            }

            var result = await _userManager.ChangePasswordAsync(userFound, currentPassword, newPassword);

            if (!result.Succeeded)
            {
                retorno.Message = result.Errors.FirstOrDefault()?.Description ?? "Não foi possível alterar a senha";
                retorno.StatusCode = StatusCodes.Status400BadRequest;
                retorno.Object = result.Errors;
                return retorno;
            }

            retorno.Success = true;
            retorno.StatusCode = StatusCodes.Status200OK;
            retorno.Message = "Senha alterada com sucesso";
            return retorno;
        }
        catch (System.Exception e)
        {
            retorno.Message = e.Message;
            retorno.StatusCode = StatusCodes.Status500InternalServerError;
            return retorno;
        }
    }

    public async Task<RetornoDto> UpdatePhoto(string username, string imageUrl)
    {
        var retorno = new RetornoDto();
        try
        {
            var userFound = await _userManager.Users
                .FirstOrDefaultAsync(u => u.NormalizedUserName == username.ToUpper());

            if (userFound is null)
            {
                retorno.Message = "Usuario não encontrado";
                retorno.StatusCode = StatusCodes.Status404NotFound;
                return retorno;
            }

            userFound.ImagemUrlUser = imageUrl;

            var result = await _userManager.UpdateAsync(userFound);

            if (!result.Succeeded)
            {
                retorno.Message = "Erro ao atualizar a foto";
                retorno.StatusCode = StatusCodes.Status500InternalServerError;
                retorno.Object = result.Errors;
                return retorno;
            }

            retorno.Success = true;
            retorno.StatusCode = StatusCodes.Status200OK;
            retorno.Message = "Foto atualizada com sucesso";
            retorno.Object = new { imageUrl = userFound.ImagemUrlUser };
            return retorno;
        }
        catch (System.Exception e)
        {
            retorno.Message = e.Message;
            retorno.StatusCode = StatusCodes.Status500InternalServerError;
            return retorno;
        }
    }

    [AllowAnonymous]
    public async Task<RetornoDto> GetPhotosByExternalIds(List<string> externalIds)
    {
        var retorno = new RetornoDto();
        try
        {
            var guids = (externalIds ?? new List<string>())
                .Select(x => Guid.TryParse(x, out var g) ? (Guid?)g : null)
                .Where(g => g.HasValue)
                .Select(g => g.Value)
                .Distinct()
                .ToList();

            var users = await _userManager.Users
                .Where(u => guids.Contains(u.ExternalId))
                .Select(u => new
                {
                    externalId = u.ExternalId,
                    fullName = u.FullName,
                    imageUrl = u.ImagemUrlUser
                })
                .ToListAsync();

            retorno.Success = true;
            retorno.StatusCode = StatusCodes.Status200OK;
            retorno.Object = users;
            return retorno;
        }
        catch (System.Exception e)
        {
            retorno.Message = e.Message;
            retorno.StatusCode = StatusCodes.Status500InternalServerError;
            return retorno;
        }
    }

    [AllowAnonymous]
    public async Task<RetornoDto> IsUserActive(string username)
    {
        var retorno = new RetornoDto();

        try
        {
            var userFound = await _userManager.Users.AsQueryable().FirstOrDefaultAsync(x => x.NormalizedUserName.Equals(username.ToUpper()));

            if (userFound == null)
            {
                retorno.Message = "Usuario não encontrado";
                retorno.StatusCode = StatusCodes.Status404NotFound;
                return retorno;
            }

            if (userFound.Active == false)
            {
                retorno.Message = "Usuario desativado";
                retorno.StatusCode = StatusCodes.Status200OK;
                retorno.Success = true;
                retorno.Object = false;
                return retorno;
            }

            retorno.Message = "Usuario ativo";
                retorno.StatusCode = StatusCodes.Status200OK;
                retorno.Success = true;
                retorno.Object = true;
                return retorno;
        }
        catch (System.Exception)
        {
            
            throw;
        }
    }
}
