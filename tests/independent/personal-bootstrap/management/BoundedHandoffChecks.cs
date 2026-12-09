using System.IO.Pipelines;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Orchestrix.Worker.Management;

internal static class BoundedHandoffChecks
{
    internal static async Task Run()
    {
        var bytes=Encoding.UTF8.GetBytes("""{"fixture":"bounded"}""");
        var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions {Args=[]});
        builder.Services.AddRouting();
        builder.WebHost.UseKestrel(o=>o.Listen(IPAddress.Loopback,0));
        await using var server=builder.Build();
        server.MapGet("/sealed",(HttpContext ctx)=>BoundedResponseHandoff.WriteAsync(ctx,bytes,()=>true));
        var large = new byte[2*1024*1024+7];
        new Random(506).NextBytes(large);
        server.MapGet("/history", (HttpContext ctx)=>BoundedResponseHandoff.WriteAsync(ctx,large,()=>true));
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await server.StartAsync(deadline.Token);
        try
        {
            var address=server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var http=new HttpClient(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false});
            var received=await http.GetByteArrayAsync(address+"/sealed",deadline.Token);
            if(!bytes.SequenceEqual(received)) throw new InvalidOperationException("Loopback transport lost sealed bytes.");
            Console.WriteLine("PASS real loopback Kestrel receives exact sealed response");
            var stream=await http.GetByteArrayAsync(address+"/history",deadline.Token);
            if(!large.SequenceEqual(stream)) throw new InvalidOperationException("Large history boundary changed bytes.");
            Console.WriteLine("PASS complete multimegabyte historical response across bounded writes");
        }
        finally { await server.StopAsync(deadline.Token); }

        var ctx=new DefaultHttpContext();
        var blocked=new DelayedBody();
        ctx.Features.Set<IHttpResponseBodyFeature>(blocked);
        using var authority=new SemaphoreSlim(1,1);
        await authority.WaitAsync();
        async Task Serve()
        {
            try {await BoundedResponseHandoff.WriteAsync(ctx,bytes,()=>true);}
            finally {authority.Release();}
        }
        var serving=Serve();
        await blocked.Started.Task.WaitAsync(deadline.Token);
        if (authority.Wait(0)) throw new InvalidOperationException("Withdrawal acquired an in-flight handoff.");
        try {await serving; throw new InvalidOperationException("A stalled transport completed.");}
        catch(OperationCanceledException) {}
        if(!authority.Wait(0)) throw new InvalidOperationException("Timed-out transport held authority.");
        blocked.Resume.SetResult();
        if(blocked.Stream.Length!=0) throw new InvalidOperationException("Canceled handoff disclosed late payload.");
        Console.WriteLine("PASS delayed acknowledgment keeps authority until bounded cancellation and hands over zero late bytes");
        var revoked = new DelayedBody();
        var delayedContext = new DefaultHttpContext();
        delayedContext.Features.Set<IHttpResponseBodyFeature>(revoked);
        var current = true;
        var pending = BoundedResponseHandoff.WriteAsync(delayedContext,bytes,()=>current);
        await revoked.Started.Task.WaitAsync(deadline.Token);
        current = false;
        revoked.Resume.SetResult();
        try { await pending; throw new InvalidOperationException("Revoked identity disclosed first chunk."); }
        catch(IOException) {}
        if(revoked.Stream.Length!=0) throw new InvalidOperationException("Late first chunk.");
        Console.WriteLine("PASS identity withdrawal during asynchronous Start suppresses first payload");
        var firstPage = new FirstPageBody();
        var pageContext = new DefaultHttpContext();
        pageContext.Features.Set<IHttpResponseBodyFeature>(firstPage);
        current = true;
        var pages = BoundedResponseHandoff.WriteAsync(pageContext,large,()=>current);
        await firstPage.Started.Task.WaitAsync(deadline.Token);
        current = false;
        firstPage.Resume.SetResult();
        try { await pages; throw new InvalidOperationException("Revoked identity disclosed remaining chunks."); }
        catch(IOException) {}
        if(firstPage.Advanced!=64*1024) throw new InvalidOperationException("Revoked identity received an additional chunk.");
        Console.WriteLine("PASS withdrawal during first flush suppresses every following chunk");
        var flushing=new BlockedFlush();
        var second=new DefaultHttpContext();
        second.Features.Set<IHttpResponseBodyFeature>(flushing);
        using var databaseCancellation=new CancellationTokenSource();
        var writing=BoundedResponseHandoff.WriteAsync(second,bytes,()=>true,databaseCancellation.Token);
        await flushing.FlushPending.Task.WaitAsync(deadline.Token);
        if(flushing.Advanced!=bytes.Length || writing.IsCompleted) throw new InvalidOperationException("Flush did not retain the handoff.");
        databaseCancellation.Cancel();
        try {await writing;throw new InvalidOperationException("Canceled grant reported delivery.");}
        catch(OperationCanceledException){}
        if(!flushing.Canceled) throw new InvalidOperationException("Storage cancellation failed to cancel the actual flush.");
        Console.WriteLine("PASS database cancellation reaches blocked transport flush after exact pipe advance");

    }

    private sealed class BlockedFlush : PipeWriter,IHttpResponseBodyFeature
    {
        private readonly byte[] storage=new byte[1024];
        public int Advanced {get;private set;}
        public bool Canceled {get;private set;}
        public TaskCompletionSource FlushPending {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override void Advance(int bytes)=>Advanced+=bytes;
        public override Memory<byte> GetMemory(int sizeHint=0)=>storage.AsMemory(Advanced);
        public override Span<byte> GetSpan(int sizeHint=0)=>storage.AsSpan(Advanced);
        public override async ValueTask<FlushResult> FlushAsync(CancellationToken token=default)
        {
            using var stopped=token.Register(()=>Canceled=true);
            FlushPending.TrySetResult();
            try {await Task.Delay(Timeout.InfiniteTimeSpan,token); return new(false,false);}
            catch(OperationCanceledException){Canceled=true;throw;}
        }
        public override void CancelPendingFlush(){}
        public override void Complete(Exception? e=null){}
        public Stream Stream=>Stream.Null;
        public PipeWriter Writer=>this;
        public void DisableBuffering(){}
        public Task CompleteAsync()=>Task.CompletedTask;
        public Task SendFileAsync(string path,long offset,long? count,CancellationToken token=default)=>throw new NotSupportedException();
        public Task StartAsync(CancellationToken token=default)=>Task.CompletedTask;
    }

    private sealed class FirstPageBody : PipeWriter, IHttpResponseBodyFeature
    {
        private byte[] buffer = new byte[64*1024];
        internal int Advanced {get;private set;}
        internal TaskCompletionSource Started {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Resume {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override void Advance(int bytes) => Advanced+=bytes;
        public override Memory<byte> GetMemory(int sizeHint=0) => buffer.AsMemory();
        public override Span<byte> GetSpan(int sizeHint=0) => buffer.AsSpan();
        public override async ValueTask<FlushResult> FlushAsync(CancellationToken token=default)
        { Started.TrySetResult(); await Resume.Task.WaitAsync(token); return new(false,false); }
        public override void CancelPendingFlush() {}
        public override void Complete(Exception? exception=null) {}
        public Stream Stream=>Stream.Null;
        public PipeWriter Writer=>this;
        public void DisableBuffering() {}
        public Task CompleteAsync()=>Task.CompletedTask;
        public Task SendFileAsync(string path,long offset,long? count,CancellationToken token=default)=>throw new NotSupportedException();
        public Task StartAsync(CancellationToken token=default)=>Task.CompletedTask;
    }

    private sealed class DelayedBody : IHttpResponseBodyFeature
    {
        public Stream Stream {get;}=new MemoryStream();
        public PipeWriter Writer=>PipeWriter.Create(Stream);
        public TaskCompletionSource Started {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void DisableBuffering(){}
        public Task CompleteAsync()=>Task.CompletedTask;
        public Task SendFileAsync(string path,long offset,long? count,CancellationToken token=default)=>throw new NotSupportedException();
        public Task StartAsync(CancellationToken token=default){Started.TrySetResult();return Resume.Task;}
    }
}
