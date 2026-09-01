namespace ChatApp.Tests;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
internal sealed class LiveFactAttribute : FactAttribute
{
    public LiveFactAttribute(string environmentVariable)
    {
        if (Environment.GetEnvironmentVariable(environmentVariable) != "1")
            Skip = $"需要显式设置 {environmentVariable}=1 才会调用真实 API。";
    }
}
