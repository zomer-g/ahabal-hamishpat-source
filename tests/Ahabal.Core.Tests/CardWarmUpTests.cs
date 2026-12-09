using Ahabal.Core.Transport;
using Ahabal.Server;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// The warm-up that raises both PIN prompts together.
///
/// Two separate TLS clients reach נט המשפט and the card caches no PIN, so two prompts is
/// structural. What was not structural is that they arrived a minute and a half apart, with
/// a screen in between announcing that everything had succeeded. They are asked for together
/// now, before the slow work — and the only way that can go wrong is by asking for *more*
/// than two, which is what these cover.
/// </summary>
public class CardWarmUpTests
{
    /// <summary>
    /// A transport that counts how many times it was asked to unlock, and how many times it
    /// actually did — the same shape as the real one, which shares its flag with the first
    /// call so the warm-up *is* that unlock rather than an extra one beside it.
    /// </summary>
    private sealed class CountingTransport : ISoapTransport
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private bool _unlocked;

        public int Asked;
        public int Prompted;

        public async Task UnlockAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Asked);

            await _gate.WaitAsync(cancellationToken);
            try
            {
                if (_unlocked) return;

                // Stands in for CardSession.Unlock — the call the lawyer sees as a dialog.
                Interlocked.Increment(ref Prompted);
                _unlocked = true;
            }
            finally
            {
                _gate.Release();
            }
        }

        public Task<Stream> PostAsync(
            string service, string soapAction, ReadOnlyMemory<byte> body,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("no calls in this test");
    }

    [Fact]
    public async Task Asking_twice_prompts_once()
    {
        var transport = new CountingTransport();
        var client = new NetHamishpatClient(transport, new ClientOptions("012345678"));

        await client.UnlockCardAsync();
        await client.UnlockCardAsync();

        Assert.Equal(2, transport.Asked);
        Assert.Equal(1, transport.Prompted);
    }

    [Fact]
    public async Task Ten_cases_starting_at_once_prompt_once()
    {
        // The case this is really about: a sweep warms the card once per case, and every one
        // of those calls runs at the same moment. Without a gate they read the flag before
        // any of them sets it, and the lawyer gets a stack of identical dialogs — which is
        // indistinguishable, from the outside, from something trying to harvest a PIN.
        var transport = new CountingTransport();
        var client = new NetHamishpatClient(transport, new ClientOptions("012345678"));

        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => client.UnlockCardAsync()));

        Assert.Equal(10, transport.Asked);
        Assert.Equal(1, transport.Prompted);
    }

    /// <summary>
    /// A transport with no card at all — the fixtures used in demo mode and in every test.
    /// </summary>
    private sealed class CardlessTransport : ISoapTransport
    {
        public Task<Stream> PostAsync(
            string service, string soapAction, ReadOnlyMemory<byte> body,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream>(Stream.Null);
    }

    [Fact]
    public async Task A_transport_with_no_card_is_asked_and_does_nothing()
    {
        // Demo mode promises no card and no network, and the warm-up is now on the path
        // every sync takes. It has to be a no-op there rather than a throw, or demo mode
        // fails at the first screen that syncs anything.
        var client = new NetHamishpatClient(new CardlessTransport(), new ClientOptions("012345678"));

        await client.UnlockCardAsync();
    }

    [Fact]
    public async Task A_dialog_placement_that_throws_does_not_fail_the_warm_up()
    {
        // What actually shipped. The shell handed the warm-up a callback that read the main
        // window's handle when it was called, and every caller is an ASP.NET request thread,
        // where WPF answers that read with "The calling thread cannot access this object".
        // The warm-up invokes it before anything else, so on the wizard's third step — the
        // one screen a first run cannot get past — the throw *was* the request: a bare 500,
        // no PIN prompt raised, and an empty portal.log behind it.
        //
        // The handle is captured on the UI thread now and cannot throw here. This is the
        // second half of that fix: placing a dialog is cosmetic, and nothing cosmetic gets
        // to fail the step that fetches a lawyer's cases.
        var asked = 0;

        var host = new AhabalHost
        {
            WatchPinPrompt = () =>
            {
                asked++;
                throw new InvalidOperationException(
                    "The calling thread cannot access this object because a different thread owns it.");
            },
        };

        await host.WarmCardAsync();
        await host.WarmCardAsync();

        // Twice, because a warm-up that survived by marking itself done would pass the first
        // assertion and quietly stop raising the prompts on every call after it.
        Assert.Equal(2, asked);
    }
}
