using System.Threading;
using System.Threading.Tasks;

namespace MiniMacro2.Automation
{
    /// <summary>Optional input extensions; host owns key state and implements Core cleanup.</summary>
    public interface IExtendedInputActions
    {
        Task KeyDownAsync(string key, CancellationToken token);
        Task KeyUpAsync(string key, CancellationToken token);
        Task TypeAsync(string text, CancellationToken token);
        Task MoveAsync(int x, int y, CancellationToken token);
        Task ScrollAsync(int delta, CancellationToken token);
    }

    public interface IScreenQueryActions
    {
        Task<string> PixelAsync(int x, int y, CancellationToken token);
        Task<bool> WindowActiveAsync(string title, CancellationToken token);
    }

    public interface IRuleCommandActions
    {
        Task ExecuteRuleAsync(string rule, string command, CancellationToken token);
        Task<string> RuleResultAsync(string rule, string box, string command, CancellationToken token);
    }
}
