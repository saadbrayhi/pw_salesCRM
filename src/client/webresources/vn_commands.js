var VN = window.VN || {};

VN.Commands = (function () {
  "use strict";

  const LEAD = "vn_lead";
  const OPPORTUNITY = "vn_opportunity";
  const LINE = "vn_opportunityline";
  const DIALOG = "vn_vn_m3_command_input";
  const CLOSE_STAGE = 100000003;
  const NEXT_STAGE = new Map([
    [100000000, 100000001],
    [100000001, 100000002],
    [100000002, CLOSE_STAGE],
  ]);
  const busy = new Set();
  const drafts = new Map();

  function localError(message) {
    const error = new Error(message);
    error.crmClientMessage = message;
    return error;
  }

  function guid(value) {
    const id = typeof value === "string" ? value.replace(/^\{|\}$/g, "").toLowerCase() : "";
    if (!/^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/.test(id) ||
        id === "00000000-0000-0000-0000-000000000000") {
      throw localError("Select a saved record before continuing.");
    }
    return id;
  }

  function dateOnly(value) {
    if (!/^\d{4}-\d{2}-\d{2}$/.test(value)) {
      throw localError("Enter a valid date.");
    }
    return value + "T00:00:00Z";
  }

  function alert(title, text) {
    return Xrm.Navigation.openAlertDialog({ title, text, confirmButtonLabel: "OK" });
  }

  function confirm(title, text, confirmButtonLabel) {
    return Xrm.Navigation.openConfirmDialog({
      title, text, confirmButtonLabel, cancelButtonLabel: "Cancel",
    }).then((result) => result.confirmed);
  }

  function crmError(error) {
    const message = typeof error?.message === "string" ? error.message : "";
    const rule = message.match(/\bCRM\d{3}:\s*([^\r\n]+)/);
    const correlation = message.match(/Correlation ID:\s*([0-9a-f-]{36})/i);
    return {
      code: rule?.[0].slice(0, 6),
      text: rule ? rule[0] + (correlation ? "\nCorrelation ID: " + correlation[1] : "") : null,
    };
  }

  function isDefinitiveRejection(error) {
    const code = Number(error?.errorCode) >>> 0;
    const status = error?.status;
    return Boolean(error?.crmClientMessage || crmError(error).code ||
      (code >= 0x80040000 && code <= 0x8004ffff) ||
      (status >= 400 && status < 500 && status !== 408));
  }

  function requireClean(form) {
    if (form.data.entity.getIsDirty()) {
      throw localError("Save your changes before running this command.");
    }
  }

  async function run(form, table, title, handler) {
    let key;
    try {
      if (form?.data?.entity?.getEntityName() !== table) {
        throw localError("Open the related record form to run this command.");
      }
      const id = guid(form.data.entity.getId());
      const recordKey = table + ":" + id;
      if (busy.has(recordKey)) return;

      requireClean(form);
      busy.add(recordKey);
      key = recordKey;
      await handler({ form, table, id, key });
    } catch (error) {
      const crm = crmError(error);
      if (crm.code === "CRM021") {
        await alert(title, crm.text + "\nRefresh the record and review the saved values before retrying.");
      } else {
        const fallback = isDefinitiveRejection(error) ? "Dataverse rejected the operation."
          : "Dataverse could not confirm the operation. Refresh and review the saved record before retrying.";
        await alert(title, error?.crmClientMessage || crm.text || fallback);
      }
    } finally {
      if (key) busy.delete(key);
    }
  }

  async function snapshot(record, extraColumns = "") {
    const columns = record.table === LEAD ? "statuscode" : "statuscode,vn_stage";
    const selected = extraColumns ? columns + "," + extraColumns : columns;
    const current = await Xrm.WebApi.online.retrieveRecord(record.table, record.id, "?$select=" + selected);

    if (typeof current["@odata.etag"] !== "string" || !current["@odata.etag"])
      throw localError("The saved record version could not be read.");

    for (const column of columns.split(",")) {
      const visible = record.form.getAttribute(column)?.getValue();

      if (visible != null && visible !== current[column])
        throw localError("The saved stage or status has changed. Refresh the form before continuing.");
    }

  return {
    rowVersion: current["@odata.etag"],
    stage: current.vn_stage,
    currentApprovalId: current._vn_currentapproval_value
  };
}

  async function action(record, operationName, values) {
    requireClean(record.form);
    const entitySet = {
      [LEAD]: "vn_leads",
      [OPPORTUNITY]: "vn_opportunities",
    }[record.table];
    if (!entitySet) {
      throw localError("Unsupported action table.");
    }

    const url = Xrm.Utility.getGlobalContext().getClientUrl() + "/api/data/v9.2/" +
      entitySet + "(" + record.id + ")/Microsoft.Dynamics.CRM." + operationName;
    const response = await fetch(url, {
      method: "POST",
      credentials: "same-origin",
      headers: {
        Accept: "application/json",
        "Content-Type": "application/json; charset=utf-8",
        "OData-Version": "4.0",
        "OData-MaxVersion": "4.0",
      },
      body: JSON.stringify(values),
    });

    const result = await response.json().catch(() => null);
    if (response.ok) {
      return result;
    }

    const failure = new Error(result?.error?.message || "Dataverse did not return an Action result.");
    failure.status = response.status;
    failure.errorCode = result?.error?.code;
    throw failure;
  }

  async function refresh(record, correlationId) {
    try {
      await record.form.data.refresh(false);
      record.form.ui.refreshRibbon();
      record.form.ui.controls.forEach((control) => {
        if (control.getControlType() === "subgrid" && control.getEntityName() === LINE) {
          control.refresh();
        }
      });
    } catch {
      await alert("Refresh the record", "Reopen the record to see the latest saved values." +
        (correlationId ? "\nCorrelation ID: " + correlationId : ""));
    }
  }

  async function collect(record, kind, title, options) {
    const draftKey = record.key + ":" + kind;
    const token = "VN.M3.Dialog." + crypto.randomUUID();
    const draft = drafts.get(draftKey) || {};
    sessionStorage.setItem(token, JSON.stringify({ kind, options, draft }));
    try {
      await Xrm.Navigation.navigateTo({ pageType: "webresource", webresourceName: DIALOG, data: token }, {
        target: 2, position: 1, width: { value: 500, unit: "px" }, height: { value: 500, unit: "px" }, title,
      });
      const result = JSON.parse(sessionStorage.getItem(token))?.result;
      if (!result) return null;
      drafts.set(draftKey, result);
      return { values: result, clear: () => drafts.delete(draftKey) };
    } finally {
      sessionStorage.removeItem(token);
    }
  }

  async function lookup(table, conditions) {
    const rows = await Xrm.Utility.lookupObjects({
      defaultEntityType: table,
      entityTypes: [table],
      allowMultiSelect: false,
      disableMru: true,
      filters: [{ entityLogicalName: table, filterXml: "<filter>" + conditions + "</filter>" }],
    });
    if (!rows?.length) return null;
    return { id: guid(rows[0].id), name: rows[0].name };
  }

  const active = "<condition attribute='statecode' operator='eq' value='0'/>";
  const byParent = (column, id) => "<condition attribute='" + column + "' operator='eq' value='" + id + "'/>";

  function qualify(form) {
    return run(form, LEAD, "Qualify Lead", async (record) => {
      const { rowVersion: version } = await snapshot(record);
      const input = await collect(record, "Qualify", "Qualify Lead");
      if (!input) return;
      const values = input.values;
      const request = {
        ExpectedRowVersion: version,
        OpportunityName: values.opportunityName,
        ExpectedCloseDate: dateOnly(values.date),
      };
      const account = values.customerPath !== "bothNew" ? await lookup("account", active) : null;
      if (values.customerPath !== "bothNew" && !account) return;

      const contact = values.customerPath === "reuseBoth"
        ? await lookup("contact", active + byParent("parentcustomerid", account.id))
        : null;
      if (values.customerPath === "reuseBoth" && !contact) return;

      if (account) request.ExistingAccountId = account.id;
      if (contact) request.ExistingContactId = contact.id;
      const path = contact ? "Reuse Account " + account.name + " and Contact " + contact.name + "."
        : account ? "Reuse Account " + account.name + " and create a Contact from this Lead."
        : "Create both a new Account and a new Contact from this Lead.";
      if (!await confirm("Qualify Lead", path + "\nCreate Opportunity \"" + values.opportunityName + "\"?", "Qualify")) return;

      let result;
      try {
        result = await action(record, "vn_QualifyLead", request);
        if (typeof result?.OpportunityId !== "string" || !result.OpportunityId) {
          throw new Error("The qualification response did not include an Opportunity.");
        }
      } catch (error) {
        if (isDefinitiveRejection(error)) throw error;

        const opportunityId = await readSavedQualification(record);
        if (!opportunityId) throw error;

        input.clear();
        await refresh(record);
        await alert("Saved qualification found",
          "The Lead already links to Opportunity " + opportunityId + ". This request's outcome could not be confirmed.");
        return;
      }

      input.clear();
      await refresh(record, result.CorrelationId);
      await alert("Lead qualified", (result.WasAlreadyQualified ? "Existing Opportunity: " : "Created Opportunity: ") +
        result.OpportunityId + (result.CorrelationId ? "\nCorrelation ID: " + result.CorrelationId : ""));
    });
  }

  async function readSavedQualification(record) {
    const api = Xrm.WebApi.online;
    try {
      const lead = await api.retrieveRecord(LEAD, record.id,
        "?$select=statuscode,_vn_account_value,_vn_contact_value,_vn_opportunity_value");
      if (lead.statuscode !== 100000002) return null;

      const accountId = guid(lead._vn_account_value);
      const contactId = guid(lead._vn_contact_value);
      const opportunityId = guid(lead._vn_opportunity_value);
      const [opportunity] = await Promise.all([
        api.retrieveRecord(OPPORTUNITY, opportunityId,
          "?$select=_vn_originatinglead_value,_vn_account_value,_vn_primarycontact_value"),
        api.retrieveRecord("account", accountId, "?$select=accountid"),
        api.retrieveRecord("contact", contactId, "?$select=contactid"),
      ]);
      return opportunity._vn_originatinglead_value === record.id &&
        opportunity._vn_account_value === accountId &&
        opportunity._vn_primarycontact_value === contactId ? opportunityId : null;
    } catch {
      return null;
    }
  }

  function transition(form, command) {
    return run(form, OPPORTUNITY, command + " Opportunity", async (record) => {
      const saved = await snapshot(record);
      const request = { Command: command, ExpectedRowVersion: saved.rowVersion };
      if (command === "Advance") {
        const nextStage = NEXT_STAGE.get(saved.stage);
        if (saved.stage === CLOSE_STAGE) throw localError("No further stage advancement is allowed.");
        if (nextStage === undefined) throw localError("The saved Opportunity stage could not be read. Refresh before continuing.");
        request.TargetStage = nextStage;
      }
      let input;
      if (command !== "Advance") {
        const options = command === "Lost" ? form.getAttribute("vn_lossreason")?.getOptions() : undefined;
        if (command === "Lost" && !options?.length) {
          throw localError("Loss Reason choices are unavailable on this form.");
        }
        input = await collect(record, command, "Mark as " + command, options);
        if (!input) return;

        request.Comments = input.values.comments;
        request.ActualCloseDate = dateOnly(input.values.date);
        if (command === "Lost") request.LossReason = Number(input.values.lossReason);
      }

      const description = command === "Advance" ? "Advance this Opportunity to its next sales stage?"
        : "Mark this Opportunity " + command + " and close its commercial record?";
      if (!await confirm(command + " Opportunity", description, command)) return;
      const result = await action(record, "vn_TransitionOpportunity", request);
      input?.clear();
      await refresh(record, result.CorrelationId);
    });
  }

  function pendingLineKey(record) {
    return "VN.M3.PendingLine." + guid(Xrm.Utility.getGlobalContext().userSettings.userId) + "." + record.id;
  }

  async function readLine(record, lineId) {
    const columns = "vn_opportunitylineid,vn_snapshotname,_vn_product_value,vn_quantity,vn_discountpercent";
    const filter = "vn_opportunitylineid eq " + lineId + " and _vn_opportunity_value eq " + record.id;
    const result = await Xrm.WebApi.online.retrieveMultipleRecords(LINE,
      "?$select=" + columns + "&$filter=" + encodeURIComponent(filter) + "&$top=1");
    return result.entities[0];
  }

  function matchesLine(line, saved) {
    return line?._vn_product_value === saved.ProductId &&
      line.vn_quantity === saved.Quantity && line.vn_discountpercent === saved.DiscountPercent;
  }

  function addLine(form) {
    return run(form, OPPORTUNITY, "Add Line", async (record) => {
      const { rowVersion: version } = await snapshot(record);
      const storageKey = pendingLineKey(record);
      const pending = JSON.parse(sessionStorage.getItem(storageKey));
      let values = pending;

      if (values) {
        const line = await readLine(record, guid(values.LineId));
        if (line) {
          sessionStorage.removeItem(storageKey);
          if (!matchesLine(line, values)) throw localError("The saved Line differs from the previous Add. Review the Lines before adding again.");
          drafts.delete(record.key + ":Add");
          await refresh(record);
          await alert("Line saved", "The previous Add already saved this Line under the Opportunity.");
          return;
        }
        if (!await confirm("Retry Add Line", "The previous Line is absent. Retry that Add with the same Line identifier?", "Retry Add")) return;
      } else {
        const product = await lookup("vn_product", active);
        if (!product) return;
        const input = await collect(record, "Add", "Add " + product.name);
        if (!input) return;

        values = {
          LineId: crypto.randomUUID(),
          ProductId: product.id,
          Quantity: Number(input.values.quantity),
          DiscountPercent: Number(input.values.discountPercent),
        };
        if (!await confirm("Add Line", "Add " + product.name + " to this Opportunity?", "Add")) return;
      }

      sessionStorage.setItem(storageKey, JSON.stringify(values));
      let result;
      try {
        result = await action(record, "vn_EditOpportunityLine", {
          Operation: "Add", ExpectedRowVersion: version, ...values,
        });
      } catch (error) {
        const code = crmError(error).code;
        if (code === "CRM008" || code === "CRM009") {
          sessionStorage.removeItem(storageKey);
          throw error;
        }

        let line;
        try {
          line = await readLine(record, values.LineId);
        } catch {
          throw error;
        }
        if (!matchesLine(line, values)) throw error;

        sessionStorage.removeItem(storageKey);
        drafts.delete(record.key + ":Add");
        await refresh(record);
        await alert("Line saved", "Readback confirmed the Line was saved under this Opportunity.");
        return;
      }
      sessionStorage.removeItem(storageKey);
      drafts.delete(record.key + ":Add");
      await refresh(record, result.CorrelationId);
    });
  }

  function removeLine(form, selectedIds) {
    return run(form, OPPORTUNITY, "Remove Line", async (record) => {
      const { rowVersion: version } = await snapshot(record);
      if (selectedIds?.length > 1) throw localError("Select one Line to remove.");
      const selected = Array.isArray(selectedIds) && selectedIds.length
        ? { id: guid(selectedIds[0]) }
        : await lookup(LINE, byParent("vn_opportunity", record.id));
      if (!selected) return;

      const line = await readLine(record, selected.id);
      if (!line) throw localError("The selected Line is unavailable on this Opportunity. Refresh before continuing.");
      const parent = form.data.entity.getPrimaryAttributeValue() || record.id;
      if (!await confirm("Remove Line", "Remove " + (line.vn_snapshotname || selected.id) + " from " + parent + "?", "Remove")) return;
      let result;
      try {
        result = await action(record, "vn_EditOpportunityLine", {
          Operation: "Remove", ExpectedRowVersion: version, LineId: selected.id,
        });
        if (result?.LineId?.toLowerCase() !== selected.id) {
          throw new Error("The response did not confirm the selected Line.");
        }
      } catch (error) {
        if (isDefinitiveRejection(error)) throw error;

        let lineAfter;
        try {
          lineAfter = await readLine(record, selected.id);
        } catch {
          throw error;
        }
        await refresh(record);
        await alert("Remove outcome unconfirmed", lineAfter
          ? "The selected Line is still visible on this Opportunity. Review the saved record before retrying."
          : "No matching Line is visible on this Opportunity. Review the saved record and totals before retrying.");
        return;
      }
      await refresh(record, result.CorrelationId);
    });
  }

  function manageApproval(form, operation) {
  const submit = operation === "Submit";
  const title = submit ? "Submit Approval" : "Cancel Approval";

  return run(form, OPPORTUNITY, title, async (record) => {
    const saved = await snapshot(record, "_vn_currentapproval_value");

    const request = {
      Operation: operation,
      ExpectedRowVersion: saved.rowVersion
    };

    if (!submit) {
      if (!saved.currentApprovalId)
        throw localError("There is no current Approval Request.");

      request.RequestId = guid(saved.currentApprovalId);
    }

    const message = submit
      ? "Submit this Opportunity for Manager approval?"
      : "Cancel the current Approval Request?";

    if (!await confirm(title, message, operation))
      return;

    const result = await action(record, "vn_ManageDealApproval", request);

    if (result?.Accepted !== true ||
        result.Result !== (submit ? 100000000 : 100000005) ||
        typeof result.RequestId !== "string" ||
        (!submit && result.RequestId.toLowerCase() !== request.RequestId))
      throw new Error("The approval outcome could not be confirmed.");

    await refresh(record, result.CorrelationId);

    await alert(title, submit
      ? "Approval Request submitted successfully."
      : "Approval Request cancelled successfully.");
  });
}
  function unavailable(command, milestone) {
    return alert(command + " unavailable", "This operation requires the server-side API scheduled for " + milestone + ".");
  }

  return {
    unavailable,
    qualify,
    advance: (primaryControl) => transition(primaryControl, "Advance"),
    won: (primaryControl) => transition(primaryControl, "Won"),
    lost: (primaryControl) => transition(primaryControl, "Lost"),
    addLine,
    removeLine,
    submitApproval: (primaryControl) => manageApproval(primaryControl, "Submit"),
    cancelApproval: (primaryControl) => manageApproval(primaryControl, "Cancel"),
  };
})();
