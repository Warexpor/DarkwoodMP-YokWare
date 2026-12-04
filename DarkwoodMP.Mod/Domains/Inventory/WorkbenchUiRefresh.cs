using DWMPHorde.Logging;
using UnityEngine;

namespace DWMPHorde.Networking
{
    /// <summary>
    /// A workbench is open here and its pile changed on the wire: refresh the menus in place
    /// so the other player sees new recipes and upgrades without closing and reopening it.
    /// </summary>
    internal static class WorkbenchUiRefresh
    {
        internal static void RefreshIfWorkbenchOpen(Inventory changed)
        {
            try
            {
                if (Player.Instance == null || changed == null)
                    return;
                Inventory opened = Player.Instance.openedItemInventory;
                Inventory pile = Player.Instance.openedItemInventory2;
                if (opened == null || !opened.isWorkbench)
                    return;
                Workbench wb = opened.workbench;
                if (wb == null)
                    wb = opened.GetComponent<Workbench>();
                if (wb == null && opened.transform != null && opened.transform.parent != null)
                    wb = opened.transform.parent.GetComponent<Workbench>();
                if (wb == null && pile != null)
                    wb = pile.GetComponentInParent<Workbench>();
                if (wb == null && changed != null)
                    wb = changed.GetComponentInParent<Workbench>();
                if (wb == null || wb.workbenchInventory == null)
                    return;
                if (changed != opened && changed != pile
                    && changed != wb.normalInventory && changed != wb.workbenchInventory)
                    return;
                wb.refreshWorkbenchUpgrade();
                wb.workbenchInventory.refreshRecipes();
                try { Player.Instance.refreshRecipes(); }
                catch (System.Exception ex) { ModLog.Swallowed(ex); }
            }
            catch (System.Exception ex)
            {
                if (ModRuntime.VerboseLogging)
                    ModRuntime.Log?.LogWarning("[Workbench] refresh after pile sync: " + ex.Message);
                else
                    ModLog.Swallowed(ex);
            }
        }
    }
}
