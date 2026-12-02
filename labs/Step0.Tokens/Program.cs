using System.Numerics.Tensors;

// Theree checks where we already know the answer
Console.WriteLine(Cosine([1,0], [1,0])); // same direction -> expect 1
Console.WriteLine(Cosine([1, 0], [0, 1])); // right angle -> expect 0
Console.WriteLine(Cosine([1, 1], [-1, -1])); //opposite -> expect -1

//Compare with the library version
float[] a = [1, 2, 3];
float[] b = [2, 3, 4];
Console.WriteLine($"mine: {Cosine(a,b)}, library: {TensorPrimitives.CosineSimilarity(a, b)}");

static float Cosine(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
{
    float dot = 0, lengthA = 0, lengthB = 0;

	for (int i = 0; i < a.Length; i++)
	{
		dot += a[i] * b[i]; // multiply pair by pair, add up
		lengthA += a[i] * a[i]; // squared length of a, built up as we go
		lengthB += b[i] * b[i]; // squared length of b
	}

	return dot / (MathF.Sqrt(lengthA) * MathF.Sqrt(lengthB));
}
