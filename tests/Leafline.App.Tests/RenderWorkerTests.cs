using System;
using System.Collections.Generic;
using System.Threading;
using Xunit;

namespace Leafline.App.Tests
{
    public class RenderWorkerTests
    {
        static List<RenderJob> Jobs(params (string key, Action<CancellationToken> run)[] j) { var l = new List<RenderJob>(); foreach (var x in j) l.Add(new RenderJob { Key = x.key, Run = x.run }); return l; }

        [Fact]
        public void A_job_wanted_again_while_its_cancelled_run_winds_down_still_runs()
        {
            var owner = new object(); using (var started = new ManualResetEventSlim()) using (var release = new ManualResetEventSlim()) using (var again = new ManualResetEventSlim())
            {
                RenderWorker.Submit(owner, Jobs(("a", ct => { started.Set(); release.Wait(5000); ct.ThrowIfCancellationRequested(); }))); Assert.True(started.Wait(5000));
                RenderWorker.Submit(owner, Jobs(("b", ct => { }))); // cancels a
                RenderWorker.Submit(owner, Jobs(("a", ct => again.Set()))); release.Set();
                Assert.True(again.Wait(3000), "the page part would never be drawn"); Assert.True(SpinWait.SpinUntil(() => RenderWorker.IsIdle, 3000));
            }
        }

        [Fact]
        public void The_worker_becomes_idle_when_the_only_job_was_already_running()
        {
            var owner = new object(); int runs = 0; using (var started = new ManualResetEventSlim()) using (var release = new ManualResetEventSlim())
            {
                Action<CancellationToken> run = ct => { runs++; started.Set(); release.Wait(5000); };
                RenderWorker.Submit(owner, Jobs(("a", run))); Assert.True(started.Wait(5000)); RenderWorker.Submit(owner, Jobs(("a", run))); release.Set();
                Assert.True(SpinWait.SpinUntil(() => RenderWorker.IsIdle, 3000), "never idle"); Assert.Equal(1, runs);
            }
        }
    }
}
