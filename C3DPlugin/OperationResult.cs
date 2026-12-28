namespace C3DPlugin
{
    /// <summary>
    /// Outcome of an import or export, with text suitable for showing to the user.
    /// </summary>
    public sealed record OperationResult(bool Success, string Message)
    {
        public static OperationResult Ok(string message) => new(true, message);
        public static OperationResult Fail(string message) => new(false, message);
    }
}
