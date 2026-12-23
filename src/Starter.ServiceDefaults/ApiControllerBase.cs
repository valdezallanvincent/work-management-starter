using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;

namespace Starter.ServiceDefaults;

/// <remarks>Controllers declare only success codes other than 200. ApiDescription describes the errors, for all of them.</remarks>
[ApiController]
[ApiVersion(1.0)]
public abstract class ApiControllerBase : ControllerBase;
