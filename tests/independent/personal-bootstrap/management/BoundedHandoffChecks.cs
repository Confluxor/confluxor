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
        server.MapGet("/sealed",(HttpContext ctx)=>BoundedResponseHandoff.WriteAsync(ctx,bytes));
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await server.StartAsync(deadline.Token);
        try
        {
            var address=server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var http=new HttpClient(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false});
            var received=await http.GetByteArrayAsync(address+"/sealed",deadline.Token);
            if(!bytes.SequenceEqual(received)) throw new InvalidOperationException("Loopback transport lost sealed bytes.");
            Console.WriteLine("PASS real loopback Kestrel receives exact sealed response");
        }
        finally { await server.StopAsync(deadline.Token); }

        var ctx=new DefaultHttpContext();
        var blocked=new DelayedBody();
        ctx.Features.Set<IHttpResponseBodyFeature>(blocked);
        using var authority=new SemaphoreSlim(1,1);
        await authority.WaitAsync();
        async Task Serve()
        {
            try {await BoundedResponseHandoff.WriteAsync(ctx,bytes);}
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
