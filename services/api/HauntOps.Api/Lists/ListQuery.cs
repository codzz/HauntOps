using System.Globalization;
using System.Linq.Expressions;

namespace HauntOps.Api.Lists;

/// <summary>
/// One allowed <c>sort</c> value. <see cref="Order"/> receives the descending flag and appends the tiebreak itself,
/// so each endpoint states its full, total order in one place.
/// </summary>
public sealed record SortOption<T>(string Name, bool DefaultDescending, Func<IQueryable<T>, bool, IOrderedQueryable<T>> Order);

/// <summary>Validated paging and sort input. <see cref="Take"/> is null only when the endpoint allows an unlimited page.</summary>
public sealed record ListRequest<T>(int Skip, int? Take, SortOption<T> Sort, bool Descending);

/// <summary>Parses and validates <c>skip</c>, <c>take</c>, <c>sort</c> and <c>dir</c> against a per-endpoint allow-list.</summary>
public static class ListQuery
{
    public const string TotalCountHeader = "X-Total-Count";

    /// <summary>
    /// Returns false and a 400 validation problem naming every bad parameter, or true and the request.
    /// An absent <paramref name="take"/> gives <paramref name="defaultTake"/>; a null default means no limit.
    /// A null <paramref name="maxTake"/> means any positive take is accepted.
    /// </summary>
    public static bool TryParse<T>(
        int? skip, int? take, string? sort, string? dir, int? defaultTake, int? maxTake,
        IReadOnlyList<SortOption<T>> options, SortOption<T> fallback,
        out ListRequest<T> request, out IResult? problem)
    {
        var errors = new Dictionary<string, string[]>();

        if (skip < 0) errors["skip"] = ["Skip must be 0 or greater."];

        if (take is { } t && (t < 1 || t > (maxTake ?? int.MaxValue)))
            errors["take"] = [maxTake is { } max ? $"Take must be between 1 and {max}." : "Take must be 1 or greater."];

        var option = fallback;
        // An empty value (for example "?sort=") counts as absent, so a client that clears a parameter gets the default.
        if (!string.IsNullOrEmpty(sort))
        {
            var match = options.FirstOrDefault(o => string.Equals(o.Name, sort, StringComparison.OrdinalIgnoreCase));
            if (match is null) errors["sort"] = [$"Sort must be one of: {string.Join(", ", options.Select(o => o.Name))}."];
            else option = match;
        }

        bool? descending = null;
        if (!string.IsNullOrEmpty(dir))
        {
            if (string.Equals(dir, "asc", StringComparison.OrdinalIgnoreCase)) descending = false;
            else if (string.Equals(dir, "desc", StringComparison.OrdinalIgnoreCase)) descending = true;
            else errors["dir"] = ["Dir must be asc or desc."];
        }

        if (errors.Count > 0)
        {
            request = new ListRequest<T>(0, defaultTake, fallback, fallback.DefaultDescending);
            problem = Results.ValidationProblem(errors);
            return false;
        }

        request = new ListRequest<T>(skip ?? 0, take ?? defaultTake, option, descending ?? option.DefaultDescending);
        problem = null;
        return true;
    }

    public static IOrderedQueryable<T> OrderByDirection<T, TKey>(this IQueryable<T> query, Expression<Func<T, TKey>> key, bool descending) =>
        descending ? query.OrderByDescending(key) : query.OrderBy(key);

    public static IOrderedQueryable<T> ThenByDirection<T, TKey>(this IOrderedQueryable<T> query, Expression<Func<T, TKey>> key, bool descending) =>
        descending ? query.ThenByDescending(key) : query.ThenBy(key);

    /// <summary>Writes the size of the filtered, scoped set for endpoints whose body stays a JSON array.</summary>
    public static void SetTotal(HttpResponse response, int total) =>
        response.Headers[TotalCountHeader] = total.ToString(CultureInfo.InvariantCulture);
}
