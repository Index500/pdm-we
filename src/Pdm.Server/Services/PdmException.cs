using Pdm.Contracts;

namespace Pdm.Server.Services;

/// <summary>Fachlicher Fehler, der als <see cref="PdmProblem"/> mit passendem HTTP-Status zurueckgegeben wird.</summary>
public sealed class PdmException(int statusCode, string code, string message, IReadOnlyList<string>? details = null)
    : Exception(message)
{
    public int StatusCode { get; } = statusCode;

    public string Code { get; } = code;

    public IReadOnlyList<string>? Details { get; } = details;

    public PdmProblem ToProblem() => new(Code, Message, Details);

    public static PdmException BadRequest(string message, IReadOnlyList<string>? details = null) =>
        new(StatusCodes.Status400BadRequest, PdmProblemCodes.InvalidRequest, message, details);

    public static PdmException NotFound(string message) =>
        new(StatusCodes.Status404NotFound, PdmProblemCodes.NotFound, message);
}
