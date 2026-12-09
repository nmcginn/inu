using Inu.Core.Http;

namespace Inu.Core.Tests.Http;

public sealed class HttpStatusTests
{
    [Theory]
    [InlineData(100, StatusClass.Success)]
    [InlineData(204, StatusClass.Success)]
    [InlineData(299, StatusClass.Success)]
    [InlineData(300, StatusClass.Redirect)]
    [InlineData(304, StatusClass.Redirect)]
    [InlineData(399, StatusClass.Redirect)]
    [InlineData(400, StatusClass.ClientError)]
    [InlineData(407, StatusClass.ClientError)]
    [InlineData(499, StatusClass.ClientError)]
    [InlineData(500, StatusClass.ServerError)]
    [InlineData(599, StatusClass.ServerError)]
    public void A_status_code_is_classed_by_its_hundred(int code, StatusClass expected) =>
        Assert.Equal(expected, HttpStatus.Classify(code));

    [Theory]
    [InlineData(399, false)]
    [InlineData(400, true)]
    [InlineData(503, true)]
    public void Only_4xx_and_5xx_are_errors_for_dash_f(int code, bool expected) =>
        Assert.Equal(expected, HttpStatus.IsError(code));
}
