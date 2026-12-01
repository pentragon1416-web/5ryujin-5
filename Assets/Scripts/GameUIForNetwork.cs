using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class GameUIForNetwork : MonoBehaviour
{
    private NetworkController networkController;

    public void SetNetworkController(NetworkController controller)
    {
        networkController = controller;

    }

    public void PutButton()
    {
        if (networkController == null)
        {
            PieceCursor.instance?.PutButton();
            return;
        }

        networkController.PutButton();
    }

    public void RotateButton()
    {
        if (networkController == null)
        {
            PieceCursor.instance?.RotateButton();
            return;
        }

        networkController.RotateButton();
    }

    public void FlipButton()
    {
        if (networkController == null)
        {
            PieceCursor.instance?.FlipButton();
            return;
        }

        networkController.FlipButton();
    }

    public void GiveUpButton(int playerIndex)
    {
        if (networkController == null)
        {
            Board.instance?.Giveup(playerIndex);
            return;
        }

        networkController.RpcBoardGiveUp(playerIndex);
    }

    public void TimerSkipButton(bool player)
    {
        if (networkController == null)
        {
            CpuMatchController.Active?.TryPass(player);
            return;
        }

        networkController.RpcTimerSkip(player);
    }
}
