int passed = 0;
int failed = 0;

async Task Check(string title, Func<Task> test)
{
    try
    {
        await test().WaitAsync(TimeSpan.FromSeconds(25));
        Console.WriteLine("PASS " + title);
        passed++;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("FAIL " + title + " " + ex);
        failed++;
    }
}

await DiagnosticQualityTests.RunAsync(Check);

try
{
    await CoreConsumerDiagnosticQualityChecks.RunAsync();
    Console.WriteLine("PASS independent CoreConsumer diagnostic quality");
    passed++;
}
catch (Exception ex)
{
    Console.Error.WriteLine("FAIL independent CoreConsumer diagnostic quality " + ex);
    failed++;
}

Console.WriteLine($"DIAGNOSTIC SUITE RESULT: {passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
