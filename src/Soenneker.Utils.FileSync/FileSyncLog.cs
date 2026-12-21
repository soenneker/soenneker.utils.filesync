using System;
using Microsoft.Extensions.Logging;

namespace Soenneker.Utils.FileSync;

internal static class FileSyncLog
{
    private static readonly LogDefineOptions _options = new() { SkipEnabledCheck = true };

    internal static readonly Action<ILogger, string, Exception?> Exists =
        LoggerMessage.Define<string>(LogLevel.Debug, default, "File exists: {filename}", _options);

    internal static readonly Action<ILogger, string, Exception?> Missing =
        LoggerMessage.Define<string>(LogLevel.Debug, default, "{filename} does not exist", _options);

    internal static readonly Action<ILogger, string, string, Exception?> Start =
        LoggerMessage.Define<string, string>(LogLevel.Debug, default, "{name} start for {path} ...", _options);

    internal static readonly Action<ILogger, string, Exception?> WriteStream =
        LoggerMessage.Define<string>(LogLevel.Debug, default, "Writing stream to {path} ...", _options);

    internal static readonly Action<ILogger, string, Exception?> Checking =
        LoggerMessage.Define<string>(LogLevel.Debug, default, "Checking if file exists: {filename} ...", _options);

    internal static readonly Action<ILogger, string, Exception?> Delete =
        LoggerMessage.Define<string>(LogLevel.Debug, default, "Deleting {filename} ...", _options);

    internal static readonly Action<ILogger, string, Exception?> DeleteIfExists =
        LoggerMessage.Define<string>(LogLevel.Debug, default, "Deleting file if it exists: {filename} ...", _options);

    internal static readonly Action<ILogger, string, Exception?> TryDeleteIfExists =
        LoggerMessage.Define<string>(LogLevel.Debug, default, "Trying to delete file if it exists: {filename} ...", _options);

    internal static readonly Action<ILogger, string, Exception?> Listing =
        LoggerMessage.Define<string>(LogLevel.Debug, default, "Getting all files in {directory} recursively...", _options);

    internal static readonly Action<ILogger, string, Exception?> Deleted =
        LoggerMessage.Define<string>(LogLevel.Debug, default, "Completed deleting all files from {directory}", _options);

    internal static readonly Action<ILogger, string, Exception?> TryDelete =
        LoggerMessage.Define<string>(LogLevel.Debug, default, "Trying to delete {filename} ...", _options);

    internal static readonly Action<ILogger, string, string, Exception?> Move =
        LoggerMessage.Define<string, string>(LogLevel.Debug, default, "Moving {source} to {target} ...", _options);

    internal static readonly Action<ILogger, string, string, Exception?> Moved =
        LoggerMessage.Define<string, string>(LogLevel.Debug, default, "Finished moving {source} to {target}", _options);

    internal static readonly Action<ILogger, string, string, Exception?> Copy =
        LoggerMessage.Define<string, string>(LogLevel.Debug, default, "Copying {source} to {target} ...", _options);

    internal static readonly Action<ILogger, string, string, Exception?> Copied =
        LoggerMessage.Define<string, string>(LogLevel.Debug, default, "Finished copying {source} to {target}", _options);

    internal static readonly Action<ILogger, string, string, Exception?> TryCopy =
        LoggerMessage.Define<string, string>(LogLevel.Debug, default, "Trying to copy {source} to {target} ...", _options);

    internal static readonly Action<ILogger, string, string, Exception?> CopyDirectory =
        LoggerMessage.Define<string, string>(LogLevel.Debug, default, "Copying directory {sourceDir} to {destinationDir}...", _options);

    internal static readonly Action<ILogger, string, Exception?> ListNames =
        LoggerMessage.Define<string>(LogLevel.Debug, default, "Getting all files from directory ({directory}) recursively...", _options);

    internal static readonly Action<ILogger, string, Exception?> ListInfo =
        LoggerMessage.Define<string>(LogLevel.Debug, default, "Getting all FileInfos in {directory} recursively...", _options);

    internal static readonly Action<ILogger, string, int, Exception?> ListedInfo =
        LoggerMessage.Define<string, int>(LogLevel.Debug, default, "Completed getting all files in {directory}, number: {number}", _options);
}
