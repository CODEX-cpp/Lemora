namespace VncSharpCore
{
	/// <summary>How to choose the image quality: automatically (moves along the scale following the line) or a fixed level.
	/// The numbers are saved in the connections: the old ones (Auto, Low, High) keep their value, the new levels come after.</summary>
	public enum VncQualityMode
	{
		/// <summary>starts at "Low" and moves one level up or down following the measured speed</summary>
		Auto = 0,
		/// <summary>level 2 of 5: 16 bit, JPEG 3</summary>
		Low = 1,
		/// <summary>level 5 of 5: full color, JPEG 8</summary>
		High = 2,
		/// <summary>level 1 of 5: 16 bit, JPEG 1 (the lightest)</summary>
		Minimum = 3,
		/// <summary>level 3 of 5: 16 bit, JPEG 6</summary>
		Medium = 4,
		/// <summary>level 4 of 5: full color, JPEG 5</summary>
		Good = 5,
	}
}
