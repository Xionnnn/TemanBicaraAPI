using TemanBicaraAPI.Contracts.ResponseModels.Common;
namespace TemanBicaraAPI.Commons.Exceptions;
public sealed class AuthProblem(int status, ApiError error) : ApiProblem(status, error);
