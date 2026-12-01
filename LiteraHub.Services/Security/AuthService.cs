using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Models;
using LiteraHub.Core.Security;

namespace LiteraHub.Services.Security;

public sealed class AuthService : IAuthService
{
    private const string InvalidMessage = "Invalid credentials or temporarily locked. Try again later.";

    private readonly IUserRepository _users;
    private readonly IPasswordHasher _hasher;
    private readonly ISessionContext _session;
    private readonly Lazy<string> _dummyHash;
    private UserSession? _pendingPasswordChange;
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _operation = new(1, 1);
    private long _generation;

    private bool IsCurrent(long generation)
    {
        lock (_stateLock) return _generation == generation;
    }

    private long Generation()
    {
        lock (_stateLock) return _generation;
    }

    public AuthService(IUserRepository users, IPasswordHasher hasher, ISessionContext session)
    {
        _users = users;
        _hasher = hasher;
        _session = session;
        _dummyHash = new Lazy<string>(() => hasher.Hash("not-a-real-password-1"));
    }

    public async Task<AuthResult> LoginAsync(string username, string password)
    {
        if (!_operation.Wait(0))
            return AuthResult.Fail(AuthFailure.InvalidCredentials, "An account operation is already in progress.");
        try
        {
            long generation;
            lock (_stateLock)
            {
                generation = ++_generation;
                _pendingPasswordChange = null;
                _session.SignOut();
            }
            return await LoginCoreAsync(username, password, generation);
        }
        finally { _operation.Release(); }
    }

    private async Task<AuthResult> LoginCoreAsync(string username, string password, long generation)
    {
        username = (username ?? "").Trim();
        if (username.Length == 0 || string.IsNullOrEmpty(password))
            return AuthResult.Fail(AuthFailure.InvalidCredentials, "Enter your username and password.");

        var dummyHash = await Task.Run(() => _dummyHash.Value);
        var (user, retryAfterSeconds) = await _users.AuthenticateAsync(username, password, _hasher.Verify, dummyHash);
        if (retryAfterSeconds > 0)
            return AuthResult.Fail(AuthFailure.TemporarilyLocked, "Login temporarily restricted.") with { RetryAfterSeconds = retryAfterSeconds };

        if (user is null)
            return AuthResult.Fail(AuthFailure.InvalidCredentials, InvalidMessage);

        if (!user.IsActive)
            return AuthResult.Fail(AuthFailure.AccountDisabled, "This account is disabled. Contact the administrator.");

        if (!StudentAccountPolicy.IsValidIdentity(user.RoleName, user.StudentId))
            return AuthResult.Fail(AuthFailure.RoleNotAllowed, "Account identity is unavailable. Please see the librarian.");

        lock (_stateLock)
        {
            if (_generation != generation)
                return AuthResult.Fail(AuthFailure.InvalidCredentials, "Sign-in was cancelled. Try again.");
            var session = ToSession(user);
            if (user.MustChangePassword)
            {
                _pendingPasswordChange = session;
                return AuthResult.Ok(session, mustChangePassword: true);
            }
            _session.SignIn(session);
            return AuthResult.Ok(session, mustChangePassword: false);
        }
    }

    public async Task<ServiceResult> ChangePasswordAsync(int userId, string currentPassword, string newPassword)
    {
        if (!_operation.Wait(0))
            return ServiceResult.Fail("An account operation is already in progress.");
        try { return await ChangePasswordCoreAsync(userId, currentPassword, newPassword, Generation()); }
        finally { _operation.Release(); }
    }

    private async Task<ServiceResult> ChangePasswordCoreAsync(int userId, string currentPassword, string newPassword, long generation)
    {
        var expected = _session.Current ?? _pendingPasswordChange;
        if (expected is null || expected.UserId != userId)
            return ServiceResult.Fail("Sign in before changing your password.");
        if (_session.Current is null && StudentAccountPolicy.IsStudentRole(expected.RoleName))
            return ServiceResult.Fail("Complete your student account setup first.");
        var user = await _users.GetByIdAsync(userId);
        if (user is null || !StudentAccountPolicy.MatchesSession(user, expected))
            return ServiceResult.Fail("Account not found.");

        var currentOk = await Task.Run(() => _hasher.Verify(currentPassword ?? "", user.PasswordHash));
        if (!currentOk)
            return ServiceResult.Fail("The current password is incorrect.");

        var problem = PasswordPolicy.Validate(newPassword, currentPassword ?? "", user.Username);
        if (problem is not null)
            return ServiceResult.Fail(problem);

        var newHash = await Task.Run(() => _hasher.Hash(newPassword));
        if (!IsCurrent(generation) || (_session.Current ?? _pendingPasswordChange) != expected ||
            !await _users.UpdatePasswordAsync(user.UserId, user.PasswordHash, newHash, mustChangePassword: false, expectedSessionVersion: expected.SessionVersion))
            return ServiceResult.Fail("Account changed or is temporarily locked. Sign in again and retry.");
        // Recheck eligibility after the password update, before establishing the session.
        var refreshed = await _users.GetByIdAsync(userId);
        lock (_stateLock)
        {
            if (_generation != generation)
                return ServiceResult.Fail("Account operation cancelled. Sign in again.");
            if (refreshed is null || refreshed.MustChangePassword || !StudentAccountPolicy.MatchesSession(refreshed, expected) ||
                (_session.Current ?? _pendingPasswordChange) != expected)
            {
                Logout();
                return ServiceResult.Fail("Account changed. Sign in again.");
            }
            _pendingPasswordChange = null;
            if (_session.Current is null) _session.SignIn(ToSession(refreshed));

            return ServiceResult.Ok();
        }
    }

    public async Task<ServiceResult> CompleteStudentSetupAsync(int userId, string currentPassword, string newUsername, string newPassword)
    {
        if (!_operation.Wait(0))
            return ServiceResult.Fail("An account operation is already in progress.");
        try { return await CompleteStudentSetupCoreAsync(userId, currentPassword, newUsername, newPassword, Generation()); }
        finally { _operation.Release(); }
    }

    private async Task<ServiceResult> CompleteStudentSetupCoreAsync(int userId, string currentPassword, string newUsername, string newPassword, long generation)
    {
        var expected = _pendingPasswordChange;
        if (_session.Current is not null || expected is null || expected.UserId != userId ||
            !StudentAccountPolicy.IsStudentRole(expected.RoleName) || expected.StudentId is not > 0)
            return ServiceResult.Fail("Sign in with your student credentials before completing setup.");
        newUsername = (newUsername ?? "").Trim();
        if (!StudentAccountPolicy.IsValidUsername(newUsername) || StudentAccountPolicy.IsReservedStudentIdentifier(newUsername))
            return ServiceResult.Fail("Choose a username with 3–50 letters, numbers, periods, underscores or hyphens. The STU- prefix is reserved.");
        var user = await _users.GetByIdAsync(userId);
        if (user is null || !user.MustChangePassword || !StudentAccountPolicy.MatchesSession(user, expected) ||
            !string.Equals(user.Username, expected.Username, StringComparison.Ordinal))
            return ServiceResult.Fail("Account changed. Sign in again.");
        if (!await Task.Run(() => _hasher.Verify(currentPassword ?? "", user.PasswordHash)))
            return ServiceResult.Fail("The current password is incorrect.");
        var problem = PasswordPolicy.Validate(newPassword, currentPassword ?? "", newUsername);
        if (problem is not null) return ServiceResult.Fail(problem);
        if (string.Equals(newPassword, user.Username, StringComparison.OrdinalIgnoreCase))
            return ServiceResult.Fail("The password cannot be your current sign-in identifier.");
        var newHash = await Task.Run(() => _hasher.Hash(newPassword));
        if (!IsCurrent(generation) || _pendingPasswordChange != expected || _session.Current is not null ||
            !await _users.CompleteStudentSetupAsync(expected, user.PasswordHash, newUsername, newHash))
            return ServiceResult.Fail("Username unavailable, account changed or temporarily locked. Choose another username or sign in again.");
        var refreshed = await _users.GetByIdAsync(userId);
        lock (_stateLock)
        {
            if (_generation != generation)
                return ServiceResult.Fail("Account operation cancelled. Sign in again.");
            if (refreshed is null || refreshed.MustChangePassword || !StudentAccountPolicy.MatchesSession(refreshed, expected) ||
                !string.Equals(refreshed.Username, newUsername, StringComparison.Ordinal) ||
                _pendingPasswordChange != expected || _session.Current is not null)
            {
                Logout();
                return ServiceResult.Fail("Account changed. Sign in again with your new credentials.");
            }
            _pendingPasswordChange = null;
            _session.SignIn(ToSession(refreshed));
            return ServiceResult.Ok();
        }
    }

    public void Logout()
    {
        lock (_stateLock)
        {
            ++_generation;
            _pendingPasswordChange = null;
            _session.SignOut();
        }
    }

    private static UserSession ToSession(UserAccount user) =>
        new(user.UserId, user.Username, user.RoleName, user.StudentId) { SessionVersion = user.SessionVersion };
}