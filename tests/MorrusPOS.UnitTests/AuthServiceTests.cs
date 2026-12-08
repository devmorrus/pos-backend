using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using MorrusPOS.Application.Common.Interfaces;
using MorrusPOS.Application.Features.Auth;
using MorrusPOS.Domain.Entities;
using MorrusPOS.Infrastructure.Persistence;
using MorrusPOS.Infrastructure.Services;
using NSubstitute;

namespace MorrusPOS.UnitTests;

public class AuthServiceTests
{
    [Fact]
    public async Task LoginAndRefresh_Should_PersistEachUsersBusinessId_WithoutAuthenticatedContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        using var db = new AppDbContext(options);
        var hasher = Substitute.For<IPasswordHasher>();
        hasher.Verify("password", "hash").Returns(true);
        var jwt = Substitute.For<IJwtTokenService>();
        jwt.GenerateRefreshToken().Returns(_ => Guid.NewGuid().ToString());
        var service = new AuthService(db, hasher, jwt);

        var role = new Role { Name = "Owner" };
        db.Roles.Add(role);
        var users = Enumerable.Range(1, 2).Select(index => new User
        {
            Name = $"Owner {index}",
            Email = $"owner{index}@example.com",
            PasswordHash = "hash",
            Role = role,
            Business = new Business { Name = $"Business {index}", Category = "Retail" }
        }).ToList();
        db.Users.AddRange(users);
        await db.SaveChangesAsync();

        foreach (var user in users)
        {
            var login = await service.LoginAsync(new LoginRequest(user.Email, "password"));
            var original = await db.RefreshTokens.SingleAsync(token => token.Token == login.RefreshToken);
            original.BusinessId.Should().Be(user.BusinessId!.Value);
            original.UserId.Should().Be(user.Id);

            var refreshed = await service.RefreshTokenAsync(new RefreshTokenRequest(login.RefreshToken));
            var rotated = await db.RefreshTokens.SingleAsync(token => token.Token == refreshed.RefreshToken);
            rotated.BusinessId.Should().Be(user.BusinessId.Value);
            rotated.UserId.Should().Be(user.Id);
            original.IsRevoked.Should().BeTrue();

            var reuse = () => service.RefreshTokenAsync(new RefreshTokenRequest(login.RefreshToken));
            await reuse.Should().ThrowAsync<UnauthorizedAccessException>();
        }

        var invalidLogin = () => service.LoginAsync(new LoginRequest(users[0].Email, "wrong"));
        await invalidLogin.Should().ThrowAsync<UnauthorizedAccessException>();
        (await db.RefreshTokens.CountAsync()).Should().Be(4);
    }
}
