namespace AutoBodyService.Application.Profiles;

public sealed record OwnProfile(string Name, string Phone, string Language);
public enum ProfileUpdateResult { Success, NotFound, Conflict }
public enum PasswordChangeResult { Success, NotFound, Invalid, Conflict }
public enum PhoneChangeResult { Success, NotFound, InvalidPhone, InvalidPassword, PhoneTaken, Conflict }

public interface IProfileService
{
    Task<OwnProfile?> GetAsync(string userId);
    Task<ProfileUpdateResult> UpdateNameAsync(string userId, string name);
    Task<ProfileUpdateResult> UpdateLanguageAsync(string userId, string language);
    Task<PasswordChangeResult> ChangePasswordAsync(string userId, string currentPassword, string newPassword);
    Task<PhoneChangeResult> ChangePhoneAsync(string userId, string expectedPhone, string newPhone, string currentPassword);
}
