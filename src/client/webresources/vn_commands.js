var VN = window.VN || {};

VN.Commands = {
  unavailable: function (command, milestone) {
    return Xrm.Navigation.openAlertDialog({
      title: command + " unavailable",
      text:
        "This operation requires the server-side API " +
        "scheduled for " +
        milestone +
        ".",
      confirmButtonLabel: "OK",
    });
  },

  qualify: function (primaryControl) {
    return VN.Commands.unavailable("Qualify", "M3");
  },

  advance: function (primaryControl) {
    return VN.Commands.unavailable("Advance", "M3");
  },

  won: function (primaryControl) {
    return VN.Commands.unavailable("Won", "M3");
  },

  lost: function (primaryControl) {
    return VN.Commands.unavailable("Lost", "M3");
  },

  addLine: function (primaryControl) {
    return VN.Commands.unavailable("Add Line", "M3");
  },

  removeLine: function (primaryControl) {
    return VN.Commands.unavailable("Remove Line", "M3");
  },

  submitApproval: function (primaryControl) {
    return VN.Commands.unavailable("Submit Approval", "M5");
  },

  cancelApproval: function (primaryControl) {
    return VN.Commands.unavailable("Cancel Approval", "M5");
  },
};
