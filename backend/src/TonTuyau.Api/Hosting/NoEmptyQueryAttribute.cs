using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Primitives;
using TonTuyau.Application.Browse;

namespace TonTuyau.Api.Hosting;

/// <summary>
/// Refuses (400) these query parameters given empty (<c>?videos=</c>), where leaving one out means something wide:
/// ASP.NET Core binds both to null, so a purge of no video would purge the whole channel (2.3.1).
/// </summary>
/// <param name="names">Not those that may be empty by contract (<c>format</c>: the settings' one).</param>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class NoEmptyQueryAttribute(params string[] names) : ActionFilterAttribute
{
    public IReadOnlyList<string> Names { get; } = names;

    public override void OnActionExecuting(ActionExecutingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        foreach (string name in Names)
        {
            if (context.HttpContext.Request.Query.TryGetValue(name, out StringValues given)
                && string.IsNullOrWhiteSpace(given.ToString()))
            {
                throw RequestRules.Invalid(name, "is empty: give it a value, or leave it out.");
            }
        }
    }
}
