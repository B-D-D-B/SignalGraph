using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

public sealed class RecordingAdxHandler : HttpMessageHandler
{
    public int Calls,Disposed;
    public string Response="{\"Tables\":[{\"TableName\":\"PrimaryResult\",\"Columns\":[{\"ColumnName\":\"RunId\",\"DataType\":\"String\"},{\"ColumnName\":\"Id\",\"DataType\":\"Int32\"}],\"Rows\":[[\"abc\",7]]}]}";
    public HttpStatusCode Status=HttpStatusCode.OK;
    public bool Throw;
    public string Uri,Method,Body,Audience,AuthorizationScheme,RequestId;
    public HttpRequestMessage LastRequest;
    public TrackedContent LastContent;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        Calls++;LastRequest=request;Uri=request.RequestUri.AbsoluteUri;Method=request.Method.Method;Body=await request.Content.ReadAsStringAsync(token);AuthorizationScheme=request.Headers.Authorization?.Scheme;RequestId=string.Join("",request.Headers.GetValues("x-ms-client-request-id"));
        if(!Uri.StartsWith("https://free-test.westus3.kusto.windows.net/v1/rest/",StringComparison.Ordinal))throw new InvalidOperationException("Unexpected synthetic destination.");
        if(Throw)throw new OperationCanceledException("synthetic secret transport cancellation");
        return new HttpResponseMessage(Status){Content=LastContent=new TrackedContent(Response)};
    }
    protected override void Dispose(bool disposing){if(disposing)Disposed++;base.Dispose(disposing);}
}
public sealed class TrackedContent : StringContent
{
    public bool Disposed;
    public TrackedContent(string text):base(text){}
    protected override void Dispose(bool disposing){if(disposing)Disposed=true;base.Dispose(disposing);}
}
