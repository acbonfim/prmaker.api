using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using cliqx.auth.api.Dtos;

namespace ProAuth.Services.Contracts;

public interface IUserService
{
    Task<RetornoDto> RegisterUser (UserDto User);
    Task<RetornoDto> LoginUser (UserLoginDto User);
    Task<RetornoDto> LoginWithPasskey(cliqx.auth.api.Models.Identity.User user, string passkeyId);
    Task RecordPasskeyFailure(cliqx.auth.api.Models.Identity.User? user, string? passkeyId);
    Task<RetornoDto> GenerateApiKey(string username);
    Task<RetornoDto> IsUserActive(string username);
    Task<RetornoDto> RefreshToken(TokenDto tokenDto);
    Task<RetornoDto> ConfirmEmail(string userName, string code);
    Task<RetornoDto> GetAllUsers(int page, int itemsPerPage, string? search = null);
    Task<RetornoDto> ActiveToggle(int userId, bool isActive);
    Task<RetornoDto> UpdateUser(UpdateUserDto userDto);
    Task<RetornoDto> UpdateUserRoles(int userId, List<string> roles);
    Task<RetornoDto> ChangePassword(string username, string currentPassword, string newPassword);
    Task<RetornoDto> UpdatePhoto(string username, string imageUrl);
    Task<RetornoDto> GetPhotosByExternalIds(List<string> externalIds);

}
