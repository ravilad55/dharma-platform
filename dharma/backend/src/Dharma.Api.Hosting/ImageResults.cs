using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Api.Hosting;

public static class ImageResults
{
    /// <summary>
    /// Streams a stored image (the caller has already authorized it). The content type comes from
    /// the server's own byte check at upload; <c>nosniff</c> and a locked-down CSP stop browsers from
    /// treating the bytes as anything else. No file name or path is ever sent.
    /// </summary>
    public static FileStreamResult ImageFile(this ControllerBase controller, Stream content, string contentType, string cacheControl)
    {
        ArgumentNullException.ThrowIfNull(controller);
        var headers = controller.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        headers.CacheControl = cacheControl;
        return controller.File(content, contentType);
    }

    /// <summary>404 <c>image_not_found</c>: no visible product, no stored image, or its file is missing.</summary>
    public static ObjectResult ImageNotFound(this ControllerBase controller) =>
        controller.Problem("image_not_found", StatusCodes.Status404NotFound, "Image not found", "The product has no image that you can view.");
}
