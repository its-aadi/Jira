using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace WorkOps.Services;

public static class UiToastExtensions
{
    public const string SuccessKey = "UiToast.Success";
    public const string ErrorKey = "UiToast.Error";
    public const string InfoKey = "UiToast.Info";

    public static void SetSuccess(this ITempDataDictionary tempData, string message) =>
        tempData[SuccessKey] = message;

    public static void SetError(this ITempDataDictionary tempData, string message) =>
        tempData[ErrorKey] = message;

    public static void SetInfo(this ITempDataDictionary tempData, string message) =>
        tempData[InfoKey] = message;
}
