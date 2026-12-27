import type { IInputs } from "./generated/ManifestTypes";
import type { DealHealthFacts } from "./types";

export interface PanelInputs {facts: DealHealthFacts;stage: string;nextStep: string;}

const stageLabels: Record<number, string> = {
    100000000: "Qualify",
    100000001: "Develop",
    100000002: "Propose",
    100000003: "Close"
};

function validDate(value: Date | null | undefined): value is Date {
    return value instanceof Date &&
        Number.isFinite(value.getTime());
}

export function toDateOnly(value: Date | null | undefined): string | null {

    if (!validDate(value)) {
        return null;
    }

    const year = value.getFullYear();
    const month = ("0" + (value.getMonth() + 1)).slice(-2);
    const day = ("0" + value.getDate()).slice(-2);

    return `${year}-${month}-${day}`;
}

export function readPanelInputs(inputs: IInputs): PanelInputs {
    const progress = inputs.lastProgressOn?.raw;
    const stage = inputs.stage?.raw;
    const nextStep = inputs.nextStep?.raw?.trim();
    const stageLabel = typeof stage === "number"
        ? stageLabels[stage]
        : undefined;

    return {
        facts: {
            lastProgressOn: validDate(progress)
                ? progress
                : null,

            expectedCloseDate:
                toDateOnly(inputs.expectedCloseDate?.raw),

            nextFollowupDate:
                toDateOnly(inputs.nextFollowupDate?.raw),

            stateCode: inputs.stateCode?.raw ?? null       
        },

        stage: stageLabel ?? "Not available",

        nextStep: nextStep?.length ? nextStep : "Not available"
    };
}