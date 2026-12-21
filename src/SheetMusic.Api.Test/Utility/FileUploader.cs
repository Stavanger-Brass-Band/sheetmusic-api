using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;

namespace SheetMusic.Api.Test.Utility;

public static class FileUploader
{
    // The API only requires a non-empty file name; content is never staged on disk.
    private const string StreamUploadFileName = "upload.pdf";

    public static async Task<bool> UploadOneFile(string fileName, string fileContent, HttpClient client, string endpoint)
    {
        using var fileStream = new MemoryStream(Encoding.UTF8.GetBytes(fileContent));
        var content = new StreamContent(fileStream);
        content.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "file", FileName = fileName };
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        using var formData = new MultipartFormDataContent();
        formData.Add(content);
        var response = await client.PostAsync(endpoint, formData);

        if (!response.IsSuccessStatusCode)
        {
            var responseContent = await response.Content.ReadAsStringAsync();
            Console.WriteLine($"Error during upload: [{response.StatusCode}] {responseContent}");
            return false;
        }
        else
        {
            Console.WriteLine("Completed successfully");
            return true;
        }
    }

    public static async Task<HttpResponseMessage> UploadOneFileAndGetResponse(string fileName, string fileContent, HttpClient client, string endpoint)
    {
        using var fileStream = new MemoryStream(Encoding.UTF8.GetBytes(fileContent));
        var content = new StreamContent(fileStream);
        content.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "file", FileName = fileName };
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        using var formData = new MultipartFormDataContent();
        formData.Add(content);
        return await client.PostAsync(endpoint, formData);
    }

    public static async Task UploadFromStream(Stream stream, HttpClient client, string endpoint)
    {
        var content = new StreamContent(stream);
        content.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "file", FileName = StreamUploadFileName };
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        using var formData = new MultipartFormDataContent();
        formData.Add(content);
        var response = await client.PostAsync(endpoint, formData);

        if (!response.IsSuccessStatusCode)
        {
            var responseContent = await response.Content.ReadAsStringAsync();
            Console.WriteLine($"Error during upload: [{response.StatusCode}] {responseContent}");
        }
        else
        {
            Console.WriteLine("Completed successfully");
        }
    }

    public static async Task<HttpResponseMessage> UploadOneFileAndGetResponseFromStream(Stream stream, HttpClient client, string endpoint)
    {
        var content = new StreamContent(stream);
        content.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "file", FileName = StreamUploadFileName };
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        using var formData = new MultipartFormDataContent();
        formData.Add(content);
        return await client.PostAsync(endpoint, formData);
    }
}
