namespace ImageSharpClone;

/// <summary>Base exception type for this library.</summary>
public class ImageProcessingException : Exception
{
    public ImageProcessingException(string message)
        : base(message)
    {
    }

    public ImageProcessingException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>Thrown when an image stream is malformed or uses an unsupported feature.</summary>
public class InvalidImageContentException : ImageProcessingException
{
    public InvalidImageContentException(string message)
        : base(message)
    {
    }

    public InvalidImageContentException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>Thrown when no registered decoder recognises the input.</summary>
public class UnknownImageFormatException : ImageProcessingException
{
    public UnknownImageFormatException(string message)
        : base(message)
    {
    }
}

/// <summary>Thrown when an image format is recognised but cannot be handled.</summary>
public class NotSupportedImageFormatException : ImageProcessingException
{
    public NotSupportedImageFormatException(string message)
        : base(message)
    {
    }
}
