using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VpsDeploymentPanel.Web.Controllers;
using VpsDeploymentPanel.Web.Services;

namespace VpsDeploymentPanel.Tests;

public sealed class UserAccessTests
{
    [Fact]
    public void MalformedAndEmptyProjectGrantsDoNotGrantAccess()
    {
        Assert.Empty(ProjectAccess.ParseProjectIds([null, "", "Administrators", "*", Guid.Empty.ToString()]));
        var id = Guid.NewGuid();
        Assert.Equal([id], ProjectAccess.ParseProjectIds([id.ToString(), id.ToString(), "invalid"]));
    }

    [Fact]
    public void UserManagementRequiresAdministratorAndAntiforgeryValidation()
    {
        var controller = typeof(UsersController);
        var authorization = Assert.Single(controller.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>());
        Assert.Equal("Administrators", authorization.Roles);
        Assert.NotEmpty(controller.GetCustomAttributes(typeof(AutoValidateAntiforgeryTokenAttribute), true));
        Assert.DoesNotContain(controller.GetMethods(), method => method.IsDefined(typeof(AllowAnonymousAttribute), true));
    }
}
