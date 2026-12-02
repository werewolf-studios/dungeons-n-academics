using Godot;
using System;

public partial class Coin : Area3D
{
	/// <summary>
	/// Called when the player collides with the object's Area 3D node
	/// </summary>
	/// <param name="player"></param>
	public void OnBodyEntered(CharacterBody3D player)
	{
		// Collecting coins in the level is the only way to obtain them.
		SaveManager.Instance.PlayerData.Coins += 1;
		GD.Print("Coin Picked Up");

		//deletes object
		QueueFree();
	}
}
